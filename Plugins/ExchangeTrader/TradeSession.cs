namespace ExchangeTrader;

internal sealed class TradeSession(IExchangeGame game, Action<SessionStatus> publish, Action<string> log,
    Action<IReadOnlyList<StashTab>>? observeTabs = null, Action<IEnumerable<StockStack>>? observeItems = null)
{
    private static readonly TimeSpan InactivityLimit = TimeSpan.FromMinutes(10);
    private SessionStatus status = new(SessionPhase.IDLE, "Готов");

    internal async Task Run(TradingPolicy policy, CancellationToken token)
    {
        try
        {
            game.ValidateSession(token);
            Set(SessionPhase.SCANNING, "Открываю сундук");
            var scanner = new StockScanner(game);
            var (stock, catalog) = await scanner.Scan(policy.ExcludedTabs, (read, total, name) =>
            {
                status = status with { TabsRead = read, TabsTotal = total };
                Set(SessionPhase.SCANNING, name);
            }, message =>
            {
                status = status with { Skipped = status.Skipped + 1 };
                log(message);
            }, token, observeTabs, observeItems);
            status = status with { Products = stock.ByName.Count + status.Skipped };
            log($"Каталог {catalog.Select(item => item.Name).Distinct().Count()}, сверено с запасами {stock.ByName.Count}.");
            var exalted = Settlements.Product(SettlementCurrency.Exalted, stock);
            var divine = Settlements.Product(SettlementCurrency.Divine, stock);
            TradeProduct[] currencies = policy.Settlement switch
            {
                SettlementMode.Divine => [divine],
                // Exalted won the measured pass more often. Read that book last to avoid reselecting it before the draft.
                SettlementMode.Auto => [divine, exalted],
                _ => [exalted],
            };
            var availableQuotes = currencies.Where(quote => !policy.Excludes(quote) && catalog.Any(item => item.Name == quote.Name)).ToArray();
            var queue = new Queue<SaleItem>(SaleQueue.Build(stock, currencies, policy.Rules, Skip));
            status = status with { Queued = queue.Count, Remaining = queue.Count };
            var pricing = new SettlementPricing(game, exalted, divine, log);
            var orders = new OrderExecutor(game);
            var collection = new CollectionManager(game);
            var stash = new StashManager(game);
            bool hasItemExclusions = policy.Rules.Any(rule => rule.Excluded);
            var proceeds = new Dictionary<string, long>(StringComparer.Ordinal);
            var tracked = new Dictionary<long, OrderProgress>();
            var leftListed = new HashSet<long>();
            var relists = new Dictionary<string, int>(StringComparer.Ordinal);
            int reservedGold = 0;
            var reservesFromReturns = new Dictionary<string, long>(StringComparer.Ordinal);

            while (true)
            {
                if (!queue.TryPeek(out var item))
                {
                    var board = await ReadAndCollect();
                    if (queue.Count > 0) continue;
                    if (await RecycleStalledOrder(board)) continue;
                    int active = tracked.Count;
                    if (active == 0) break;

                    await StoreProceedsWhileTrading();
                    Set(SessionPhase.WAITING_FOR_BUYER, $"Жду покупателей. Активных ордеров: {active}.");
                    await game.WaitForOrdersPoll(token);
                    continue;
                }

                if (item.Replacement == null && status.GoldSpent + reservedGold >= policy.SessionGoldBudget)
                {
                    Skip($"{item.Product.Name} — бюджет комиссий исчерпан или зарезервирован под возвраты.");
                    queue.Dequeue();
                    status = status with { Remaining = queue.Count };
                    continue;
                }
                if (!await AwaitSpace()) break;
                Set(SessionPhase.SELLING, item.Product.Name);
                try
                {
                    var prepared = await WithOpenExchange(async () =>
                    {
                        var quotes = item.Replacement is { } replacement ? [replacement.Order.Pair.Want] : availableQuotes;
                        var priced = await pricing.Price(item, quotes, policy, token);
                        if (item.Replacement != null && priced.Sale != item.Replacement.Order)
                            throw new MarketUnavailableException("Цена замены изменилась. Возвращённый товар оставлен в сундуке.");
                        var (sale, market, _) = priced;
                        var ask = market.Seller.Ratio.Invert();
                        var bid = market.Buyer.Ratio;
                        log($"{item.Product.Name} → {sale.Pair.Want.Name}, ask {ask.Want}:{ask.Have}, bid {bid.Want}:{bid.Have}, лот {sale.Want}:{sale.Have}.");
                        return await orders.Prepare(priced, token);
                    });
                    int allowance = item.Replacement?.GoldCost ?? policy.SessionGoldBudget - status.GoldSpent - reservedGold;
                    if (prepared.Draft.GoldCost > allowance)
                        throw new MarketUnavailableException($"Комиссия {prepared.Draft.GoldCost} превышает доступный бюджет {allowance}.");
                    var order = await orders.Place(prepared, token);
                    if (order.Active) tracked[order.Id] = new(order, game.Now);
                    status = status with { Placed = status.Placed + 1, GoldSpent = checked(status.GoldSpent + prepared.Draft.GoldCost) };
                    var placed = prepared.Draft.Order;
                    log($"{item.Product.Name}: {placed.Have} → {placed.Want} {placed.Pair.Want.Name}, ордер {order.Id}.");
                }
                catch (MarketUnavailableException ex)
                {
                    Skip($"{item.Product.Name} — {ex.Message}");
                }
                queue.Dequeue();
                reservedGold -= item.Replacement?.GoldCost ?? 0;
                status = status with { Remaining = queue.Count };
            }
            await DepositProceeds();
            Set(SessionPhase.FINISHED, queue.Count == 0 ? "Допустимые лоты обработаны, доступная выручка в сундуке." :
                $"Свободных слотов нет. Оставлено в сундуке лотов: {queue.Count}.");

            bool CanClaim(OwnOrder order) => !hasItemExclusions || order.Pair is { } pair &&
                !policy.Excludes(pair.Want) && (order.RemainingGoods == 0 || !policy.Excludes(pair.Have));

            bool HasClaimableProceeds(ExchangeOrders board) =>
                board.Orders.Any(order => order.HasReceipt && CanClaim(order));

            async Task<T> WithOpenExchange<T>(Func<Task<T>> readOrPrepare)
            {
                try { return await readOrPrepare(); }
                catch (ExchangeClosedException)
                {
                    await game.OpenExchange(token);
                    log("Биржа открыта заново. Перечитываю текущее состояние.");
                    return await readOrPrepare();
                }
            }

            async Task<ExchangeOrders> ReadAndCollect()
            {
                while (true)
                {
                    var board = await WithOpenExchange(() => game.ReadOrders(token));
                    if (await CollectCancelled(board)) continue;
                    if (!HasClaimableProceeds(board)) return board;
                    await CollectAvailable();
                }
            }

            async Task<bool> AwaitSpace()
            {
                var startedWaiting = game.Now;
                while (true)
                {
                    var board = await WithOpenExchange(() => game.ReadOrders(token));
                    if (await CollectCancelled(board)) continue;
                    if (!board.HasSpace && HasClaimableProceeds(board))
                    {
                        await CollectAvailable();
                        await StoreProceedsWhileTrading();
                        continue;
                    }
                    if (await RecycleStalledOrder(board)) continue;
                    await StoreProceedsWhileTrading();
                    if (board.HasSpace) return true;
                    if (!board.Orders.Any(order => order.Active))
                        throw new TradeBlockedException("Все слоты заняты ордерами, которые требуют ручного получения выручки или возврата.");
                    if (tracked.Count == 0 && game.Now - startedWaiting >= InactivityLimit)
                        return false;
                    Set(SessionPhase.WAITING_FOR_SLOT,
                        $"Жду свободный слот ({board.Used}/{board.Capacity}). В очереди: {status.Remaining}. Под таймером: {tracked.Count}.");
                    await game.WaitForOrdersPoll(token);
                }
            }

            async Task<bool> RecycleStalledOrder(ExchangeOrders board)
            {
                leftListed.RemoveWhere(id => !board.Orders.Any(order => order.Id == id && order.Active));
                status = status with { LeftListed = leftListed.Count };
                OwnOrder? stale = null;
                var now = game.Now;
                // Only a placement acknowledged in this session owns a card. An address can be reused by the UI.
                foreach (var (id, progress) in tracked.ToArray())
                {
                    var order = board.Orders.FirstOrDefault(entry => entry.Id == id);
                    if (order is not { Active: true, RemainingGoods: > 0, Pair: not null } || order.Pair != progress.Order.Pair ||
                        order.Offered != progress.Order.Offered || order.Requested != progress.Order.Requested || !CanClaim(order))
                        tracked.Remove(id);
                    else if (order != progress.Order)
                        tracked[order.Id] = new(order, now);
                    else if (now - progress.ChangedAt >= InactivityLimit)
                        stale ??= order;
                }
                if (stale?.Pair is not { } pair) return false;
                var item = new SaleItem(pair.Have, checked((int)stale.RemainingGoods));
                Draft replacement;
                try
                {
                    int availableGold = policy.SessionGoldBudget - status.GoldSpent - reservedGold;
                    if (relists.GetValueOrDefault(pair.Have.Id) >= policy.MaxRelistsPerProduct || availableGold == 0)
                        throw new MarketUnavailableException("Достигнут лимит перевыставлений или комиссий.");
                    replacement = await WithOpenExchange(async () =>
                    {
                        var priced = await pricing.Price(item, [pair.Want], policy, token);
                        var ask = priced.Market.Seller.Ratio.Invert();
                        // The best offer can be ours. Discounting our own ask would consume gold without competition.
                        if ((Int128)ask.Want * stale.Offered >= (Int128)stale.Requested * ask.Have)
                            throw new MarketUnavailableException("Конкурирующего предложения дешевле нашего нет.");
                        if (board.Orders.Any(order => order.Active && order.Pair == pair &&
                            (Int128)ask.Want * order.Offered == (Int128)order.Requested * ask.Have))
                            throw new MarketUnavailableException("Лучшая цена совпадает с нашим другим ордером.");
                        return await orders.ReadDraft(priced, token);
                    });
                    if (replacement.GoldCost > availableGold)
                        throw new MarketUnavailableException($"Комиссия {replacement.GoldCost} превышает остаток бюджета {availableGold}.");
                }
                catch (MarketUnavailableException ex)
                {
                    tracked.Remove(stale.Id);
                    leftListed.Add(stale.Id);
                    log($"{pair.Have.Name}: ордер оставлен на бирже. {ex.Message}");
                    return true;
                }
                if ((await game.ReadOrders(token)).Orders.SingleOrDefault(order => order.Id == stale.Id) != stale)
                    return true;
                if (!await game.CancelOnce(stale, replacement, token))
                {
                    tracked.Remove(stale.Id);
                    leftListed.Add(stale.Id);
                    log($"{pair.Have.Name}: перед отменой изменился ордер или черновик. Снятие не подтверждалось.");
                    return true;
                }
                var closed = (await game.ReadOrders(token)).Orders.SingleOrDefault(order => order.Id == stale.Id);
                if (closed == null || closed.Active)
                    throw new TradeBlockedException("Отмена ордера не подтверждена. Повторного нажатия не было.");
                log($"Ордер {closed.Id} снят после 10 минут без продаж. Остаток: {closed.RemainingGoods}, выручка: {closed.Unclaimed}.");
                relists[pair.Have.Id] = relists.GetValueOrDefault(pair.Have.Id) + 1;
                await RecoverReturn(closed, replacement);
                return true;
            }

            async Task<bool> CollectCancelled(ExchangeOrders board)
            {
                var cancelled = board.Orders.FirstOrDefault(order => !order.Listed && !order.Complete && order.HasReceipt && CanClaim(order));
                if (cancelled == null) return false;
                await RecoverReturn(cancelled, null);
                return true;
            }

            async Task RecoverReturn(OwnOrder closed, Draft? replacement)
            {
                var (returned, product) = await CollectAvailable(closed.Id);
                tracked.Remove(closed.Id);
                if (returned != closed.RemainingGoods || (returned > 0 && product == null) ||
                    (await game.ReadOrders(token)).Orders.Any(order => order.Id == closed.Id))
                    throw new TradeBlockedException("Возврат остатка и освобождение слота не подтверждены.");
                await StoreProceedsWhileTrading();
                if (product == null) return;
                if (replacement != null || policy.RelistPreviousReturns) QueueReturn(product, returned, replacement);
                else log($"{product.Name}: возвращено {returned} в сундук.");
            }

            void QueueReturn(TradeProduct product, long returned, Draft? replacement)
            {
                stock.ByName.TryGetValue(product.Name, out var initial);
                if (policy.Excludes(product) || currencies.Any(quote => quote.Id == product.Id || quote.Name == product.Name) ||
                    !catalog.Any(entry => entry.Name == product.Name) || initial is { Protection: not null } ||
                    initial != null && initial.Product.Id != product.Id)
                {
                    log($"{product.Name}: возвращено {returned} в сундук. Товар не подходит для продажи по текущим настройкам.");
                    return;
                }

                long reserve = policy.Rules.Where(rule => rule.Key == product.Id || rule.Key == product.Name)
                    .Select(rule => rule.Reserve).DefaultIfEmpty().Max();
                long shortfall = Math.Max(0, reserve - (initial?.Available ?? 0));
                long held = Math.Min(returned, shortfall - reservesFromReturns.GetValueOrDefault(product.Id));
                if (held > 0) reservesFromReturns[product.Id] = reservesFromReturns.GetValueOrDefault(product.Id) + held;
                long sellable = returned - held;
                if (sellable == 0)
                {
                    log($"{product.Name}: все {returned} единиц возврата оставлены в резерве.");
                    return;
                }
                if (replacement != null && (replacement.Order.Pair.Have != product || replacement.Order.Have != sellable))
                {
                    log($"{product.Name}: подтверждённый возврат отличается от черновика. Остаток оставлен в сундуке.");
                    return;
                }
                queue.Enqueue(new(product, checked((int)sellable), replacement));
                reservedGold += replacement?.GoldCost ?? 0;
                status = status with { Queued = status.Queued + 1, Remaining = queue.Count };
                log($"{product.Name}: возвращено {returned}, в конец очереди добавлено {sellable}.");
            }

            async Task<(long Quantity, TradeProduct? Product)> CollectAvailable(long? onlyOrder = null)
            {
                Set(SessionPhase.COLLECTING, "Проверяю завершённые ордера");
                long returned = 0;
                TradeProduct? returnedProduct = null;
                while (true)
                {
                    var receipt = await collection.Collect(log, token, CanClaim, onlyOrder);
                    returned = checked(returned + receipt.Returned);
                    if (receipt.ReturnedProduct is { } item)
                    {
                        if (returnedProduct != null && returnedProduct != item)
                            throw new TradeBlockedException("Получены разные товары по возврату одного ордера.");
                        returnedProduct = item;
                    }
                    foreach (var entry in receipt.Proceeds)
                    {
                        var product = stock.ByName.Values.FirstOrDefault(value => value.Product.Id == entry.Key)?.Product ??
                            new TradeProduct(entry.Key, entry.Key);
                        if (policy.Excludes(product)) throw new TradeBlockedException("Получена исключённая валюта. Перенос в сундук остановлен.");
                        proceeds[entry.Key] = checked(proceeds.GetValueOrDefault(entry.Key) + entry.Value);
                    }
                    status = status with { Collected = status.Collected + receipt.Orders };
                    if (!receipt.BackpackFull) return (returned, returnedProduct);
                    if (proceeds.Count == 0)
                    {
                        long carriedExalted = (await game.ReadBackpack(token))
                            .Where(stack => stack.Metadata == Settlements.ExaltedMetadata).Sum(stack => stack.Quantity);
                        if (carriedExalted == 0 || policy.Excludes(exalted))
                            throw new TradeBlockedException("Нет свободных ячеек в рюкзаке для получения выручки.");
                        proceeds.Add(Settlements.ExaltedMetadata, carriedExalted);
                    }
                    await StoreProceedsWhileTrading();
                    Set(SessionPhase.COLLECTING, "Продолжаю получать выручку");
                }
            }

            async Task StoreProceedsWhileTrading()
            {
                if (proceeds.Count == 0) return;
                await DepositProceeds();
                await game.OpenExchange(token);
            }

            async Task DepositProceeds()
            {
                Set(SessionPhase.DEPOSITING, "Проверяю перенос выручки");
                var deposit = await stash.Deposit(proceeds, token);
                status = status with { Deposited = status.Deposited + deposit.Transferred };
                foreach (string pending in deposit.Pending) log(pending);
                if (deposit.Pending.Count > 0) throw new TradeBlockedException("Часть выручки осталась в рюкзаке.");
                proceeds.Clear();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Set(SessionPhase.STOPPED, "Сессия остановлена."); }
        catch (TradeBlockedException ex) { Set(SessionPhase.BLOCKED, ex.Message); log(ex.Message); }
        catch (Exception ex) { Set(SessionPhase.ERROR, ex.Message); log(ex.ToString()); }
    }

    private sealed record OrderProgress(OwnOrder Order, DateTimeOffset ChangedAt);

    private void Set(SessionPhase phase, string detail)
    {
        status = status with { Phase = phase, Detail = detail };
        publish(status);
    }

    private void Skip(string message)
    {
        status = status with { Skipped = status.Skipped + 1 };
        log(message);
    }
}
