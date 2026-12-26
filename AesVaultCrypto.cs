using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WebPassword.Client
{
    public class EncryptedVaultContainer
    {
        public int Version { get; set; } = 1;
        public string ServerKeySlotBase64 { get; set; } = "";
        public string BackupSaltBase64 { get; set; } = "";
        public string BackupKeySlotBase64 { get; set; } = "";
        public string EncryptedPayloadBase64 { get; set; } = "";
    }

    public static class AesVaultCrypto
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public const string KeyApiUrl = "https://webpassword.online/api/key";

        private const int KeySize = 32;
        private const int NonceSize = 12;
        private const int TagSize = 16;

        public static string EncryptWithDualSlots(string plainJson, byte[]? serverKey32, string? backupPassphrase)
        {
            bool hasServerKey = serverKey32 != null;
            bool hasBackupPhrase = !string.IsNullOrWhiteSpace(backupPassphrase);

            if (!hasServerKey && !hasBackupPhrase)
                throw new ArgumentException("A vault key (Offset) or a backup passphrase must be provided.");

            if (hasServerKey && serverKey32!.Length != KeySize)
                throw new ArgumentException($"The key must be exactly {KeySize} bytes long (received: {serverKey32.Length}).");

            byte[] masterKey = RandomNumberGenerator.GetBytes(KeySize);

            try
            {
                var container = new EncryptedVaultContainer
                {
                    EncryptedPayloadBase64 = Convert.ToBase64String(EncryptBytes(Encoding.UTF8.GetBytes(plainJson), masterKey))
                };

                // Slot 1: Offset key (if provided)
                if (hasServerKey)
                {
                    container.ServerKeySlotBase64 = Convert.ToBase64String(EncryptBytes(masterKey, serverKey32!));
                }

                // Slot 2: Backup passphrase (if provided)
                if (hasBackupPhrase)
                {
                    byte[] salt = RandomNumberGenerator.GetBytes(16);
                    byte[] backupKey = DeriveKeyFromPassphrase(backupPassphrase!, salt);
                    try
                    {
                        container.BackupSaltBase64 = Convert.ToBase64String(salt);
                        container.BackupKeySlotBase64 = Convert.ToBase64String(EncryptBytes(masterKey, backupKey));
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(backupKey);
                    }
                }

                //return JsonSerializer.Serialize(container, JsonOptions);
                return JsonSerializer.Serialize(container, JsonOptions);
            }
            finally
            {
                if (serverKey32 != null)
                    CryptographicOperations.ZeroMemory(serverKey32);
                CryptographicOperations.ZeroMemory(masterKey);
            }
        }

        public static string DecryptWithServerKey(string containerJson, byte[] serverKey32)
        {
            var container = JsonSerializer.Deserialize<EncryptedVaultContainer>(containerJson)
                ?? throw new CryptographicException("Invalid encrypted file format.");

            if (string.IsNullOrEmpty(container.ServerKeySlotBase64))
                throw new CryptographicException("This file is encrypted with a backup passphrase only (Offset key slot is missing).");

            if (serverKey32 == null || serverKey32.Length != KeySize)
                throw new ArgumentException($"The key must be exactly {KeySize} bytes long (received: {serverKey32?.Length ?? 0}).");

            byte[] masterKey = Array.Empty<byte>();
            try
            {
                byte[] slotBytes = Convert.FromBase64String(container.ServerKeySlotBase64);
                masterKey = DecryptBytes(slotBytes, serverKey32);

                byte[] payloadBytes = Convert.FromBase64String(container.EncryptedPayloadBase64);
                byte[] plainBytes = DecryptBytes(payloadBytes, masterKey);
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(serverKey32);
                if (masterKey.Length > 0) CryptographicOperations.ZeroMemory(masterKey);
            }
        }

        public static string DecryptWithBackupPassphrase(string containerJson, string backupPassphrase)
        {
            var container = JsonSerializer.Deserialize<EncryptedVaultContainer>(containerJson)
                ?? throw new CryptographicException("Invalid encrypted file format.");

            if (string.IsNullOrEmpty(container.BackupKeySlotBase64) || string.IsNullOrEmpty(container.BackupSaltBase64))
                throw new CryptographicException("No backup passphrase is set in this file.");

            byte[] salt = Convert.FromBase64String(container.BackupSaltBase64);
            byte[] backupKey = DeriveKeyFromPassphrase(backupPassphrase, salt);
            byte[] masterKey = Array.Empty<byte>();

            try
            {
                byte[] slotBytes = Convert.FromBase64String(container.BackupKeySlotBase64);
                masterKey = DecryptBytes(slotBytes, backupKey);

                byte[] payloadBytes = Convert.FromBase64String(container.EncryptedPayloadBase64);
                byte[] plainBytes = DecryptBytes(payloadBytes, masterKey);
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(backupKey);
                if (masterKey.Length > 0) CryptographicOperations.ZeroMemory(masterKey);
            }
        }

        public static void SaveProtectedKeyCache(byte[] rawKeysBytes, string cacheFileName = "keys.txt.dpapi")
        {
            byte[] protectedBytes = ProtectedData.Protect(rawKeysBytes, null, DataProtectionScope.CurrentUser);
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, cacheFileName);
            File.WriteAllBytes(path, protectedBytes);
        }

        public static byte[] LoadProtectedKeyCache(string cacheFileName = "keys.txt.dpapi")
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, cacheFileName);
            byte[] protectedBytes = File.ReadAllBytes(path);
            return ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
        }

        private static byte[] DeriveKeyFromPassphrase(string passphrase, byte[] salt)
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(passphrase),
                salt,
                iterations: 200_000,
                HashAlgorithmName.SHA256,
                outputLength: KeySize);
        }

        private static byte[] EncryptBytes(byte[] plainBytes, byte[] key)
        {
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] tag = new byte[TagSize];
            byte[] cipher = new byte[plainBytes.Length];

            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plainBytes, cipher, tag);

            byte[] result = new byte[NonceSize + TagSize + cipher.Length];
            Buffer.BlockCopy(nonce, 0, result, 0, NonceSize);
            Buffer.BlockCopy(tag, 0, result, NonceSize, TagSize);
            Buffer.BlockCopy(cipher, 0, result, NonceSize + TagSize, cipher.Length);
            return result;
        }

        private static byte[] DecryptBytes(byte[] encryptedData, byte[] key)
        {
            if (encryptedData.Length < NonceSize + TagSize)
                throw new CryptographicException("Corrupted data block.");

            byte[] nonce = new byte[NonceSize];
            byte[] tag = new byte[TagSize];
            int cipherLen = encryptedData.Length - NonceSize - TagSize;
            byte[] cipher = new byte[cipherLen];
            byte[] plain = new byte[cipherLen];

            Buffer.BlockCopy(encryptedData, 0, nonce, 0, NonceSize);
            Buffer.BlockCopy(encryptedData, NonceSize, tag, 0, TagSize);
            Buffer.BlockCopy(encryptedData, NonceSize + TagSize, cipher, 0, cipherLen);

            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
    }
}
