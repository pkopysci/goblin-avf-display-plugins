using System.Security.Cryptography;
using System.Text;

namespace SunBriteDisplays.Veranda4;

/// <summary>
/// Implements the AES-128-CBC "Encryption Protocol for IP Control Message Exchange"
/// used by SunBrite Veranda 4 series displays, as documented on page 86 of the owner's manual.
/// </summary>
/// <remarks>
/// Each command is encrypted with a freshly generated 128-bit initialization vector (IV).
/// The IV itself is encrypted with AES-128 in ECB mode (using the same key, no IV) and sent
/// as a 16-byte prefix ahead of the AES-128-CBC encrypted command body. The display responds
/// using the same scheme with an IV of its own choosing. Plaintext command/response bodies are
/// terminated with '\r' (0x0D) and padded to a multiple of 16 bytes; no padding is appended if
/// the body is already block-aligned.
/// </remarks>
internal sealed class Veranda4CryptoProvider
{
    /// <summary>
    /// Fixed 16-byte salt used for PBKDF2 key derivation, as specified in the owner's manual.
    /// </summary>
    private static readonly byte[] KeySalt =
    [
        0x63, 0x61, 0xb8, 0x0e, 0x9b, 0xdc, 0xa6, 0x63,
        0x8d, 0x07, 0x20, 0xf2, 0xcc, 0x56, 0x8f, 0xb9
    ];

    private const int KeyIterations = 1 << 14; // 2^14, per manual
    private const int KeyLengthBytes = 16; // AES-128
    private static readonly Encoding WireEncoding = Encoding.GetEncoding("ISO-8859-1");

    private readonly byte[] _key;

    /// <summary>
    /// Derives the AES-128 key from the display's IP Control password using
    /// PBKDF2-HMAC-SHA256, per the owner's manual.
    /// </summary>
    /// <param name="password">
    /// The 8-character alphanumeric password shown on the display's IP Control Setting menu.
    /// </param>
    /// <exception cref="ArgumentException">if 'password' is null or empty.</exception>
    public Veranda4CryptoProvider(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException(
                "Veranda4CryptoProvider.ctor() - argument 'password' cannot be null or empty.",
                nameof(password));
        }

        _key = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            KeySalt,
            KeyIterations,
            HashAlgorithmName.SHA256,
            KeyLengthBytes);
    }

    /// <summary>
    /// Encrypts a plaintext command for transmission to the display.
    /// </summary>
    /// <param name="command">
    /// The plaintext command string (e.g. "POWER off"), without a trailing carriage return.
    /// </param>
    /// <returns>
    /// The bytes to send on the wire: a 16-byte AES-128-ECB encrypted IV, followed by the
    /// AES-128-CBC encrypted, '\r'-terminated command body.
    /// </returns>
    public byte[] EncryptCommand(string command)
    {
        var iv = RandomNumberGenerator.GetBytes(16);
        var body = ApplyWirePadding(WireEncoding.GetBytes(command + "\r"));

        using var aes = Aes.Create();
        aes.Key = _key;
        aes.Padding = PaddingMode.None;

        aes.Mode = CipherMode.ECB;
        using var ivEncryptor = aes.CreateEncryptor();
        var encryptedIv = ivEncryptor.TransformFinalBlock(iv, 0, iv.Length);

        aes.Mode = CipherMode.CBC;
        aes.IV = iv;
        using var bodyEncryptor = aes.CreateEncryptor();
        var encryptedBody = bodyEncryptor.TransformFinalBlock(body, 0, body.Length);

        var result = new byte[encryptedIv.Length + encryptedBody.Length];
        Buffer.BlockCopy(encryptedIv, 0, result, 0, encryptedIv.Length);
        Buffer.BlockCopy(encryptedBody, 0, result, encryptedIv.Length, encryptedBody.Length);
        return result;
    }

    /// <summary>
    /// Decrypts a response message received from the display.
    /// </summary>
    /// <param name="data">
    /// The raw response bytes as received on the wire: a 16-byte AES-128-ECB encrypted IV,
    /// followed by the AES-128-CBC encrypted response body.
    /// </param>
    /// <returns>
    /// The decrypted response text, truncated at the first newline character per the
    /// manual's guidance to ignore characters following it.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// if 'data' is not at least 32 bytes long or is not a multiple of 16 bytes.
    /// </exception>
    public string DecryptResponse(byte[] data)
    {
        if (data.Length < 32 || data.Length % 16 != 0)
        {
            throw new ArgumentException(
                $"Veranda4CryptoProvider.DecryptResponse() - 'data' must be a multiple of 16 bytes and at least 32 bytes long. Actual length: {data.Length}.",
                nameof(data));
        }

        using var aes = Aes.Create();
        aes.Key = _key;
        aes.Padding = PaddingMode.None;

        aes.Mode = CipherMode.ECB;
        using var ivDecryptor = aes.CreateDecryptor();
        var iv = ivDecryptor.TransformFinalBlock(data, 0, 16);

        aes.Mode = CipherMode.CBC;
        aes.IV = iv;
        using var bodyDecryptor = aes.CreateDecryptor();
        var body = bodyDecryptor.TransformFinalBlock(data, 16, data.Length - 16);

        var text = WireEncoding.GetString(RemoveWirePadding(body));
        var newlineIndex = text.IndexOf('\n');
        return newlineIndex >= 0 ? text[..newlineIndex] : text;
    }

    /// <summary>
    /// Pads data to a multiple of 16 bytes using the display's padding scheme: the padding
    /// byte value equals the number of bytes appended. Unlike standard PKCS7 padding, no
    /// padding is appended when the data is already block-aligned.
    /// </summary>
    private static byte[] ApplyWirePadding(byte[] data)
    {
        var remainder = data.Length % 16;
        if (remainder == 0) return data;

        var padLength = 16 - remainder;
        var padded = new byte[data.Length + padLength];
        Buffer.BlockCopy(data, 0, padded, 0, data.Length);
        for (var i = data.Length; i < padded.Length; i++)
        {
            padded[i] = (byte)padLength;
        }

        return padded;
    }

    /// <summary>
    /// Strips padding applied by <see cref="ApplyWirePadding"/>. If the trailing byte does not
    /// look like valid padding, the data is assumed to have been block-aligned with no padding
    /// applied and is returned unchanged.
    /// </summary>
    private static byte[] RemoveWirePadding(byte[] data)
    {
        if (data.Length == 0) return data;

        var padLength = data[^1];
        if (padLength is 0 or > 16 || padLength > data.Length) return data;

        for (var i = data.Length - padLength; i < data.Length; i++)
        {
            if (data[i] != padLength) return data;
        }

        return data[..^padLength];
    }
}
