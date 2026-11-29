using GameHelper.Ui;

int checks = 0;
void Check(bool condition, string description)
{
    if (!condition) throw new InvalidOperationException(description);
    checks++;
}

var line = new DialogueAction(100, 101, "Continue", "First line", false);
var offer = new DialogueAction(100, 102, "Accept Quest", "Quest offer", false);
var reward = new DialogueAction(100, 103, "Claim reward", "Choose one", false);
var progress = new NpcDialogueProgress();

Check(!progress.ShouldSend(line, 0) && progress.ShouldSend(line, 60), "Two stable readings before the first Escape");
progress.RecordEscape(line, 60, true);
Check(!progress.ShouldSend(line, 300) && progress.Status == DialogueProgressStatus.Confirming,
    "Dispatch alone is not an acknowledgement");
Check(progress.ShouldSend(line, 960), "An unchanged Continue allows one delayed retry");
progress.RecordEscape(line, 960, true);
Check(!progress.ShouldSend(line, 1860) && !progress.ShouldSend(line, 9999) &&
    progress.Status == DialogueProgressStatus.NeedsPlayer, "No third Escape on an unchanged page");

Check(!progress.ShouldSend(offer, 10000) && progress.ShouldSend(offer, 10060) &&
    progress.Status == DialogueProgressStatus.Advanced, "Two matching observations of the next page confirm advancement");
progress.RecordEscape(offer, 10060, true);
Check(!progress.ShouldSend(offer, 11000) && progress.Status == DialogueProgressStatus.NeedsPlayer,
    "An unchanged quest offer is not accepted twice");
progress.Pause(); // A trading session, overlay, or loss of focus interrupted observations.
progress.ObserveWithoutAction(false); // An unreadable page is not evidence of closure.
var rebuilt = offer with { Dialog = 201, Button = 202, InventoryOpen = true };
Check(!progress.ShouldSend(rebuilt, 12000) && !progress.ShouldSend(rebuilt, 12060),
    "Resuming after trading, rebuilding buttons, and opening inventory cannot rearm the same offer");
Check(!progress.ShouldSend(reward, 12120) && !progress.ShouldSend(reward, 12180), "Reward choice needs the player");
Check(!progress.ShouldSend(rebuilt, 12240) && !progress.ShouldSend(rebuilt, 12300),
    "Unknown panels and reward choices do not rearm the last offer");
progress.ObserveWithoutAction(true);
progress.Pause();
progress.ObserveWithoutAction(true);
Check(!progress.ShouldSend(rebuilt, 12420) && !progress.ShouldSend(rebuilt, 12480),
    "Interrupted observations of a hidden host do not confirm closure");
progress.ObserveWithoutAction(true);
progress.ObserveWithoutAction(true);
Check(progress.Status == DialogueProgressStatus.Advanced &&
    !progress.ShouldSend(rebuilt, 13000) && progress.ShouldSend(rebuilt, 13060),
    "Confirmed closure permits a new encounter with identical text");

progress = new();
Check(!progress.ShouldSend(line, 0), "Candidate acquired before another plugin takes input");
progress.Pause();
Check(!progress.ShouldSend(line, 120) && progress.ShouldSend(line, 180),
    "Resuming requires a fresh stable pair of observations");
progress.RecordEscape(line, 180, true);
var replaced = line with { Button = 300 };
Check(!progress.ShouldSend(replaced, 1100) && !progress.ShouldSend(replaced, 1160),
    "A rebuilt Continue button cannot receive a retry intended for the original");
progress = new();
progress.RecordEscape(line, 10, false);
Check(!progress.ShouldSend(line, 1200) && !progress.ShouldSend(line, 1260),
    "An incomplete input sequence does not produce a second key press");
progress = new();
progress.RecordEscape(line, 10, true);
progress.Pause();
Check(!progress.ShouldSend(line, 5000) && !progress.ShouldSend(line, 5060),
    "An obsolete retry cannot run after a long loss of focus");

var verification = new NpcQuestClientCheck();
int reads = 0;
Task<bool> Unavailable()
{
    reads++;
    return Task.FromException<bool>(new IOException("test file unavailable"));
}
Task<bool> Verified()
{
    reads++;
    return Task.FromResult(true);
}
Check(!verification.Update(0, Unavailable) && verification.Status == NpcClientStatus.ReadFailure,
    "I/O failure does not approve this executable");
Check(!verification.Update(9999, Verified) && reads == 1, "I/O retry is rate-limited");
Check(verification.Update(10000, Verified) && reads == 2 && verification.Update(20000, Unavailable) && reads == 2,
    "A fresh successful check recovers the same process and caches its verification");
verification = new();
var pending = new TaskCompletionSource<bool>();
Check(!verification.Update(0, () => pending.Task) && verification.Status == NpcClientStatus.Checking,
    "The client cannot act during an unfinished hash check");
pending.SetResult(false);
Check(!verification.Update(10, Verified) && verification.Status == NpcClientStatus.Mismatch &&
    !verification.Update(60000, Verified) && reads == 2, "A known mismatch stays blocked for this process");

Console.WriteLine($"NPC dialogue: {checks} checks passed.");
