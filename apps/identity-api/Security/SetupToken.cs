using System.Security.Cryptography;
using System.Text;

namespace IdentityApi.Security;

// 首次啟動的一次性啟動權杖：只存記憶體（僅支援單一實例），重啟即換發。
public class SetupToken
{
    private volatile string? _value;

    public string? Value => this._value;

    public string Issue() => this._value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public void Invalidate() => this._value = null;

    public bool Matches(string candidate) =>
        this._value is { } value && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(candidate));
}
