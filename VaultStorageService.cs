using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
namespace WebPassword.Client
{
    public static class VaultStorageService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        private static async Task WriteAtomicTextAsync(string filePath, string content)
        {
            string tempPath = filePath + ".tmp";
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(false));
            File.Move(tempPath, filePath, overwrite: true);
        }
        public static async Task SavePlainJsonAsync(string filePath, IEnumerable<PasswordRecord> records)
        {
            string json = JsonSerializer.Serialize(records, JsonOptions);
            await WriteAtomicTextAsync(filePath, json);
        }
        public static async Task<List<PasswordRecord>> LoadPlainJsonAsync(string filePath)
        {
            string json = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<PasswordRecord>>(json) ?? new List<PasswordRecord>();
        }
        public static async Task SaveEncryptedAsync(
            string filePath,
            IEnumerable<PasswordRecord> records,
            byte[]? serverKey32,
            string? backupPassphrase)
        {
            string plainJson = JsonSerializer.Serialize(records, JsonOptions);
            string encryptedContainer = AesVaultCrypto.EncryptWithDualSlots(
                plainJson, serverKey32, backupPassphrase);
            await WriteAtomicTextAsync(filePath, encryptedContainer);
        }
        public static async Task<List<PasswordRecord>> LoadEncryptedAsync(
            string filePath,
            byte[]? serverKey32,
            string? backupPassphrase)
        {
            string containerJson = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
            string plainJson = serverKey32 != null
                ? AesVaultCrypto.DecryptWithServerKey(containerJson, serverKey32)
                : AesVaultCrypto.DecryptWithBackupPassphrase(containerJson, backupPassphrase ?? "");
            return JsonSerializer.Deserialize<List<PasswordRecord>>(plainJson) ?? new List<PasswordRecord>();
        }
    }
}
