namespace IdentityApi.Directories;

public sealed class DirectoryUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class DirectoryPasswordPolicyException(int policyError, string message) : Exception(message)
{
    // 5 = 強度不足 (insufficientPasswordQuality / passwordTooShort 等), 8 = 歷史或沿用目前密碼 (passwordInHistory)
    public int PolicyError { get; } = policyError;

    public bool IsReused => this.PolicyError == 8;
}

public sealed class DirectoryInvalidCredentialsException(string message) : Exception(message);
