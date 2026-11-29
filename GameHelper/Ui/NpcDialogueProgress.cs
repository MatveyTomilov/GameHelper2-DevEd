namespace GameHelper.Ui;

internal readonly record struct DialogueAction(nint Dialog, nint Button, string Label, string Line, bool InventoryOpen);

internal enum DialogueProgressStatus { Waiting, Confirming, Advanced, NeedsPlayer }

internal sealed class NpcDialogueProgress
{
    private const int BetweenKeysMilliseconds = 120;
    private const int ResponseMilliseconds = 900;
    private const int RetryExpiresMilliseconds = 3000;
    private DialogueAction? candidate;
    private DialogueAction? sent;
    private bool closedLastPoll;
    private bool canRetry;
    private long sentAt;
    private long nextKeyAt;

    internal DialogueProgressStatus Status { get; private set; }

    internal void Pause()
    {
        candidate = null;
        closedLastPoll = false;
    }

    internal void ObserveWithoutAction(bool confirmedHidden)
    {
        candidate = null;
        if (confirmedHidden && closedLastPoll && sent.HasValue) Acknowledge();
        closedLastPoll = confirmedHidden;
    }

    internal bool ShouldSend(DialogueAction action, long now)
    {
        if (action.Label is not ("Continue" or "Accept Quest"))
        {
            ObserveWithoutAction(false);
            return false;
        }
        closedLastPoll = false;
        bool stable = candidate == action;
        candidate = action;
        if (!stable || now < nextKeyAt) return false;
        if (sent is not { } previous) return true;

        // Rebuilding a button or opening the inventory does not advance the NPC's page.
        if (action.Label != previous.Label || action.Line != previous.Line)
        {
            Acknowledge();
            return true;
        }

        long elapsed = now - sentAt;
        if (elapsed < ResponseMilliseconds) return false;
        if (canRetry && previous == action && elapsed <= RetryExpiresMilliseconds) return true;
        canRetry = false;
        Status = DialogueProgressStatus.NeedsPlayer;
        return false;
    }

    internal void RecordEscape(DialogueAction action, long now, bool completeKeySequence)
    {
        canRetry = !sent.HasValue && completeKeySequence && action.Label == "Continue";
        sent = action;
        sentAt = now;
        nextKeyAt = now + BetweenKeysMilliseconds;
        Status = DialogueProgressStatus.Confirming;
    }

    private void Acknowledge()
    {
        sent = null;
        canRetry = false;
        Status = DialogueProgressStatus.Advanced;
    }
}
