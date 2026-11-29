namespace GameHelper.Ui;

using System;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

internal enum NpcClientStatus { Checking, Verified, Mismatch, ReadFailure }

internal sealed class NpcQuestClientCheck
{
    private const int RetryMilliseconds = 10000;
    private Task<bool>? check;
    private long retryAt;
    internal NpcClientStatus Status { get; private set; }

    internal bool Update(long now, Func<Task<bool>> start)
    {
        if (Status is NpcClientStatus.Verified or NpcClientStatus.Mismatch)
            return Status == NpcClientStatus.Verified;
        if (now < retryAt) return false;
        try
        {
            check ??= start();
            Status = NpcClientStatus.Checking;
            if (check.IsCompleted)
                Status = check.GetAwaiter().GetResult() ? NpcClientStatus.Verified : NpcClientStatus.Mismatch;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or CryptographicException)
        {
            Console.WriteLine($"[NpcQuestAutomation] Could not verify game executable: {ex.Message}");
            check = null;
            retryAt = now + RetryMilliseconds;
            Status = NpcClientStatus.ReadFailure;
        }
        return Status == NpcClientStatus.Verified;
    }
}
