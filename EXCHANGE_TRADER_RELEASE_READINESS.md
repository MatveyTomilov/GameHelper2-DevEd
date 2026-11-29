# ExchangeTrader — готовность Release перед PoE 2 1.0

**VERIFIED для комплекта GameHelper2 Developer Edition v2.9.0 с ExchangeTrader на Steam x64 0.5.5h, Build ID `26744644`.** Сборка замораживает функциональность пятого этапа. Торговый код, ценообразование и `StockScanner` совпадают с `0cd1b37`. Единственное изменение сборки исключает отладочные символы из комплекта Release. Для проверки использованы отдельные каталоги и профили. [Пятый аудит](EXCHANGE_TRADER_FIFTH_AUDIT.md) · [Манифест Release](RELEASE_MANIFEST.json)

## Совместимость

| Статус | Конфигурация | Результат |
| --- | --- | --- |
| VERIFIED | Целевая сборка Developer Edition | Upstream `Gordin/GameHelper2 v2.9.0`, `3f1b541cb7122ab4a710529c7780a85a75b1fde7`. Комплект собран из `96fb63e802d5a570e67a045306218fd620a2efbd` на SDK `10.0.400`. Фактически загружены `GameHelper 2.9.0.0` и `ExchangeTrader 1.0.0.0` из распакованного архива. Пятый этап также использовал комплект v2.9.0 из своей сборки `60946d0`. |
| VERIFIED | Загрузка зависимостей комплекта | Проверены происхождение, версии и SHA-256 `GameOffsets 1.0.0.0`, `ImGui.NET 1.91.6.1`, `ClickableTransparentOverlay 11.1.0.0`, `Coroutine 2.1.5.0`, `ProcessMemoryUtilities 1.3.4.0`, `Newtonsoft.Json 13.0.0.0` и `McpBridge 0.1.0.0`. Наблюдалась одна загруженная DLL ExchangeTrader в отдельном контексте загрузчика. Общие DLL разрешились из комплекта, а .NET 10 — из установки Microsoft. Зафиксирован путь активной нативной `cimgui.dll`. Ошибок связывания в двух чистых запусках нет. |
| BLOCKED | Установка одной `ExchangeTrader.dll` в старый runtime из `active-runtime.txt` | При запуске точной копии обнаружен `ReflectionTypeLoadException` с отсутствующим `GameHelper.Plugin.IPluginSmokeProbe`. Версия старого ядра тоже `2.9.0.0`, его SHA-256 начинается с `79EE405D`. Пакет поставляет совместимое ядро с этим интерфейсом и `InternalsVisibleTo` для ExchangeTrader. |
| PARTIAL | Ранее открытый `Qsitgudk.exe` | Оконная инвентаризация подтвердила `E:\Gamegof\Qsitgudk.exe`, на диске версия `2.8.0.0` и SHA-256 `E6168693E03545C88A9925CFB5EBC9BE90D2552CF44123D3C9A6707F0FE69B65`. Windows не вернула список DLL процесса. Соседний `E:\Gamegof\GameHelper.dll` имеет версию `2.8.0.0`, его загрузка этим процессом не установлена. |

Пути и хеши получены отдельной диагностикой загрузки .NET. Два запуска ниже выполнены из точной распаковки ZIP, с обычным загрузчиком. [Сборки и прямые ссылки ExchangeTrader](artifacts/audit/exchange-trader-release/release-assemblies.json) · [Нативные модули](artifacts/audit/exchange-trader-release/native-modules.json) · [Ошибка старого ядра](artifacts/audit/exchange-trader-release/standalone-host-load.txt) · [Сравнение установок](artifacts/audit/exchange-trader-release/host-comparison.json)

## Два чистых запуска и профиль

| Проверка | Статус | Запуск 1 | Запуск 2 |
| --- | --- | --- | --- |
| Подключение и чтение состояния | VERIFIED | PID оверлея `24012`, `InGameState`, Dreadnought Hideout, 228 сущностей | PID `22884`, та же область и число сущностей |
| Проход через Start | VERIFIED | `IDLE → SCANNING → FINISHED`, `19/19`, очередь `247`, осталось `0` | Новый `IDLE`, независимый проход `19/19`, очередь `247`, осталось `0` |
| Реальные торговые действия | VERIFIED | Размещено `0`, получено `0`, перенесено `0` | Размещено `0`, получено `0`, перенесено `0` |
| Сохранение профиля | VERIFIED | Сохранены три SHA-256 отдельно для ExchangeTrader, ядра и флагов плагинов | Все три SHA-256 совпали после следующего Start и сохранения |

В профиле проверены Auto, демпинг `1,75%`, включённый минимум `7,25 Divine`, пять записей исключений, вкладка `7` (`FF638000:7`) и два резерва `Chaos Orb=11`, `Greater Regal Orb=8`. Обе валюты выплаты были исключены по имени и metadata. Это позволяло проверить полную очередь без расчёта реальных ордеров. Настройки шрифта и скрытия общего меню остались прежними. Сессия после рестарта начинается в `IDLE`. Координаты окна ExchangeTrader заданы при первом показе и не сохраняются по `ImGuiWindowFlags.NoSavedSettings`. [Снимки первого запуска](artifacts/audit/exchange-trader-release/clean-1-ui.json) · [Итог второго запуска](artifacts/audit/exchange-trader-release/clean-2-finished.json) · [Хеши профиля](artifacts/audit/exchange-trader-release/settings-persistence.json) · [Разметка оверлея](Plugins/ExchangeTrader/ExchangeTraderCore.cs)

**VERIFIED для миграции.** В отдельной копии старое `QuoteName = Divine Orb` преобразовалось в фиксированный `Settlement = Divine`, поле `QuoteName` обнулилось на сохранении, старое исключение `Chaos Orb` осталось. Существующие автоматические тесты подтверждают миграцию прежнего `Chaos Orb` в Exalted. [Снимки до и после](artifacts/audit/exchange-trader-release/settings-migration.json) · [Нормализация](Plugins/ExchangeTrader/ExchangeTraderSettings.cs)

## Интерфейс

| Проверка | Статус | Наблюдение |
| --- | --- | --- |
| Видимость, подсветка и повторный Start | VERIFIED | Кнопка появилась с открытым сундуком, при двойном клике перешла в зелёное отключённое состояние. Снимки одной сессии показывают от `0/19` до `19/19` без второго обхода, после `FINISHED` подсветка и Stop сняты. Повторный Start отдельно проверен в `SaleControls`. |
| Stop при закрытом сундуке | VERIFIED | В чистом Release зафиксированы `saleVisible=false`, `stopVisible=true` при активной сессии. В дополнительной копии того же ядра временная пауза перед открытием биржи дала время нажать настоящую кнопку. Итог `STOPPED`, оба флага выключены, ввод ордеров не начался. |
| Повторное открытие активной сессии | VERIFIED | В том же контроле сундук открыт заново во время паузы. Кнопка вернулась зелёной, счётчик остался `19/19`, Stop был доступен. Затем сундук закрыт и выполнен Stop. |
| Состояние биржи | VERIFIED | До и после в игре `0/10`, золото `3 729 541`. Сделок, отмен, выплат и перемещений предметов на этом этапе не было. |

Временная пауза затрагивала только контрольный вызов перед открытием биржи. Код кнопок и отмены работал штатно. Нагрузка из контрольной копии исключена из ZIP. [Закрытый сундук](artifacts/audit/exchange-trader-release/ui-control-stash-closed.json) · [Повторное открытие](artifacts/audit/exchange-trader-release/ui-control-stash-reopened.json) · [Остановка](artifacts/audit/exchange-trader-release/ui-control-stopped.json)

## Simulacrum и регрессии

**PARTIAL для Simulacrum.** История пятого этапа подтверждает карточку на 20 осколков, получение всех 20 в рюкзак и освобождение слота. После переноса в `I Have` записаны 10 осколков и 1 целый Simulacrum. Запись о 290 осколках до операции сохранена в отчёте, но доступные снимки не содержат исходного количества целых Simulacrum или их датированного инвентарного снимка. Точный прирост целых предметов восстановить нельзя. Сверка выполнена по сохранённым данным. [Диагностика пятого этапа](artifacts/audit/exchange-trader-fifth/live.json) · [Исходный отчёт](EXCHANGE_TRADER_FIFTH_AUDIT.md)

| Статус | Покрытие | Результат |
| --- | --- | --- |
| VERIFIED | Автоматический набор ExchangeTrader | **104/104**. `StockIndex`, однократный обход и нулевой повторный обход, режимы Exalted, Divine и Auto, направление стакана, демпинг, округление, цена лота, резервы и исключения, защита смешанного запаса, 10/10 и 10 → 9 → 10, защита от повторной отправки, получение порциями, Start, Stop, `FINISHED`, независимый запуск. |
| NOT TESTED в новой живой сессии | Реальная отправка/отмена, `Ctrl+Click`, `Ctrl+Right Click`, получение выплат, частичное исполнение | Рабочие операции не воспроизводились. Ранее в игре подтверждены шорткаты и получение Exalted/Divine, а также занятость 10/10 и повторное использование свободного слота. Десять одновременно незавершённых карточек остаются PARTIAL даже с учётом предыдущего аудита. |
| NOT TESTED | Клиент PoE 2 1.0 | Проверенный исполняемый файл относится к `0.5.5h`. После смены SHA-256 нужен новый контроль UI и смещений до включения торговли. |

`SignatureCheck` подтвердил уникальность шести сигнатур и SHA-256 клиента `DFC10EF7E4E4411DF7418779C5467D804DEF225E80814BE6EE88F96CBD10DCCA`. В журнале сборки остались прежние предупреждения NuGet `NU1902` и `NU1903` для ImageSharp `3.1.12`. [Результат 104 проверок](artifacts/audit/exchange-trader-release/exchange-trader-tests.txt) · [Тесты](dev/ExchangeTrader.Tests/Program.cs) · [Сигнатуры](artifacts/audit/exchange-trader-release/client-signatures.json) · [Живые проверки шорткатов](EXCHANGE_TRADER_THIRD_AUDIT.md)

## Проверенный пакет, установка и откат

**VERIFIED.** ZIP содержит 225 записей, включая `developer-build.json`. Все 224 файла полезной нагрузки из двух чистых сборок совпали по SHA-256. Служебные идентификаторы и время создания сборки различаются, поэтому для полученного ZIP зафиксирован отдельный хеш. В пакете нет отладочных символов, временных DLL и тестовых профилей. [Сравнение сборок](artifacts/audit/exchange-trader-release/reproducibility.json) · [Файлы и их хеши](RELEASE_MANIFEST.json)

| Артефакт | Значение |
| --- | --- |
| Архив | [GameHelper2-Dev-20261123-211617-release-8d10d9c5-win-x64.zip](artifacts/packages/GameHelper2-Dev-20261123-211617-release-8d10d9c5-win-x64.zip) |
| SHA-256 архива | `124F31C2FA2F52C8D5FC8C1504D9A365CC75EE36F55B1B64FD9EB34624E3E628` |
| SHA-256 `GameHelper.dll` | `BC8BB9D5DA7FF0E9323785D6861BD23134F02DB8C0004084586954E8F373B028` |
| SHA-256 `ExchangeTrader.dll` | `46F8C589B75E1AEEC59D50791E4EDB229BE2E55EE6A554FA733B6F2B84930E00` |
| Архив отката | [20261123-210058-release-dff928c0.zip](artifacts/build/20261123-210058-release-dff928c0.zip) |
| SHA-256 архива отката | `972752299C970919F09C711D17672B9ADFE5FDFD9EC7A4005BBF3CB7940420AB` |

1. Сверьте ZIP командой `Get-FileHash -Algorithm SHA256 -LiteralPath <путь-к-ZIP>`. Распакуйте весь комплект в отдельную папку. Из корня репозитория подключите `. ./dev/runtime.ps1`, затем выполните `Read-RuntimeManifest <папка-комплекта>` до копирования профиля.
2. При необходимости скопируйте свои `configs`, `imgui.ini` и `Plugins/ExchangeTrader/config/settings.json` из прежней установки. Запустите `start.ps1` из нового каталога. В чистом профиле ExchangeTrader выключен. Включайте его отдельно. Для повторных запусков профиля с включённой автоматизацией используйте `start.ps1 -AllowAutomation`. Скип диалогов автоматически приостанавливается на время работы продавца. AutoHotKeyTrigger и PickupHelper должны быть выключены.
3. Для отката закройте новый оверлей и запустите прежний отдельный каталог с его профилем. Если каталога нет, распакуйте архив отката в отдельную папку и повторите сверку манифеста. Архив пятого этапа проверен после распаковки. Плагин запустился в `IDLE` на том же клиенте. Старые профили и архивы сохранены. Рабочая `E:\Gamegof\DeveloperEdition` не заменялась. [Проверка отката](artifacts/audit/exchange-trader-release/rollback-smoke.json)

Для повторной сборки перейдите в отдельное рабочее дерево на тег `exchange-trader-pre-1.0`, который указывает на исходный коммит архива `96fb63e802d5a570e67a045306218fd620a2efbd`. Используйте PowerShell 7 x64 и SDK `10.0.400`. Выполните `./preflight.ps1`, `./build.ps1 -Configuration Release` и `./package.ps1 -RuntimeDirectory <каталог-из-вывода-build>`. Ветка `codex/exchange-trader-release-readiness` не слита. Дальнейшие изменения ExchangeTrader ограничены исправлениями ошибок и адаптацией под клиент.
