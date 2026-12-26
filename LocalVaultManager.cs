using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WebPassword.Client
{
    public class VaultManifestItem
    {
        public string AliasName { get; set; } = "";     // "a.dat" or "secret_vault.key"
        public string ShapeIcon { get; set; } = "";     // "Shape-1" or "000"
        public string CardIcon { get; set; } = "";      // "Card-1" or "111"
        public string AnimalIcon { get; set; } = "";    // "Animal-1" or "222"
        public string PhysicalName { get; set; } = "";  // "hc73g73...bin"
        public string FileHash { get; set; } = "";      // SHA-256
    }

    public static class LocalVaultManager
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private const string ManifestFileName = "vaults_manifest.json";
        private const string MasterKeyAlias = "secret_vault.key";

        // Printable ASCII character range (33 '!' .. 126 '~')
        private const int MinAscii = 33;
        private const int MaxAscii = 127;

        // Unique 64-bit prime/odd constants for the local client (differ from server constants)
        private const ulong LocalStepPrime = 0xA0761D6478BD642FUL;      // Large 64-bit prime number (wyhash)
        private const ulong LocalMixPrime1 = 0xE7037ED1A0B428DBUL;      // Odd avalanche mixing multiplier 1
        private const ulong LocalMixPrime2 = 0x8EBC6AF09C88C6E3UL;      // Odd avalanche mixing multiplier 2
        private const ulong LocalEpochPrime = 0x589965CC75374CC3UL;     // Round (epoch) number multiplier
        private const ulong LocalPinPrime = 0x1D8E4E27C47D124FUL;       // User personal PIN multiplier
        private const ulong LocalAliasPrime = 0x9E3779B185EBCA87UL;     // Vault name multiplier
        private const ulong LocalMasterKeySalt = 0xC2B2AE3D27D4EB4FUL;  // Domain separation salt for secret_vault.key

        public static List<VaultManifestItem> LoadManifest(string folder)
        {
            string path = Path.Combine(folder, ManifestFileName);
            if (!File.Exists(path)) return new List<VaultManifestItem>();
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                return JsonSerializer.Deserialize<List<VaultManifestItem>>(json) ?? new List<VaultManifestItem>();
            }
            catch
            {
                return new List<VaultManifestItem>();
            }
        }

        private static void SaveManifest(string folder, List<VaultManifestItem> items)
        {
            string path = Path.Combine(folder, ManifestFileName);
            string json = JsonSerializer.Serialize(items, JsonOptions);
            File.WriteAllText(path, json, new UTF8Encoding(false));
        }

        /// <summary>
        /// Generates local ASCII vaults (a.dat - z.dat) and the master binary key vault (secret_vault.key).
        /// </summary>
        public static int GenerateLocalVaults(string folder, int fileLength = 65536, bool overwrite = false)
        {
            Directory.CreateDirectory(folder);
            var manifest = overwrite ? new List<VaultManifestItem>() : LoadManifest(folder);
            if (overwrite)
            {
                foreach (var oldFile in Directory.GetFiles(folder, "*.bin"))
                {
                    File.Delete(oldFile);
                }
            }
            int createdCount = 0;
            int j = 1;

            // PART 1: Generate 26 ASCII vaults (a.dat - z.dat)
            for (char ch = 'a'; ch <= 'z'; ch++)
            {
                string pureAliasName = $"{ch}.dat";
                var existing = manifest.FirstOrDefault(x => x.AliasName == pureAliasName);
                if (existing != null && File.Exists(Path.Combine(folder, existing.PhysicalName)))
                {
                    j++;
                    continue;
                }
                string physicalRandomName = Guid.NewGuid().ToString("n").Substring(0, 12) + ".bin";
                string fileFullPath = Path.Combine(folder, physicalRandomName);
                byte[] buffer = new byte[fileLength];
                int lastByte = -1;
                for (int i = 0; i < fileLength; i++)
                {
                    int currentByte;
                    do
                    {
                        currentByte = RandomNumberGenerator.GetInt32(MinAscii, MaxAscii);
                    }
                    while (currentByte == lastByte);
                    buffer[i] = (byte)currentByte;
                    lastByte = currentByte;
                }
                File.WriteAllBytes(fileFullPath, buffer);
                string hashHex = Convert.ToHexStringLower(SHA256.HashData(buffer));
                if (existing != null) manifest.Remove(existing);
                manifest.Add(new VaultManifestItem
                {
                    AliasName = pureAliasName,
                    ShapeIcon = $"Shape-{j}",
                    CardIcon = $"Card-{j}",
                    AnimalIcon = $"Animal-{j}",
                    PhysicalName = physicalRandomName,
                    FileHash = hashHex
                });
                j++;
                createdCount++;
            }

            // PART 2: Generate the master binary key vault (secret_vault.key, 1 MB, bytes 0..255)
            var existingMaster = manifest.FirstOrDefault(x => x.AliasName == MasterKeyAlias);
            if (existingMaster == null || !File.Exists(Path.Combine(folder, existingMaster.PhysicalName)))
            {
                int masterFileLength = 1024 * 1024; // 1 Megabyte
                byte[] masterBuffer = new byte[masterFileLength];
                RandomNumberGenerator.Fill(masterBuffer);
                string masterPhysicalName = Guid.NewGuid().ToString("n").Substring(0, 12) + ".bin";
                string masterFullPath = Path.Combine(folder, masterPhysicalName);
                File.WriteAllBytes(masterFullPath, masterBuffer);
                string masterHashHex = Convert.ToHexStringLower(SHA256.HashData(masterBuffer));
                if (existingMaster != null) manifest.Remove(existingMaster);
                manifest.Add(new VaultManifestItem
                {
                    AliasName = MasterKeyAlias,
                    ShapeIcon = "000",
                    CardIcon = "111",
                    AnimalIcon = "222",
                    PhysicalName = masterPhysicalName,
                    FileHash = masterHashHex
                });
                createdCount++;
            }
            SaveManifest(folder, manifest);
            return createdCount;
        }

        /// <summary>
        /// Derives a 64-bit cryptographic salt from the user's personal PIN / passphrase (not stored on disk).
        /// </summary>
        private static ulong DerivePinPepper(string? userPin, string normalizedAlias)
        {
            if (string.IsNullOrEmpty(userPin))
                return 0UL;
            byte[] pinBytes = Encoding.UTF8.GetBytes(userPin);
            byte[] saltBytes = Encoding.UTF8.GetBytes("WebPassword.LocalVault.v1:" + normalizedAlias);
            byte[] derived = Rfc2898DeriveBytes.Pbkdf2(
                pinBytes,
                saltBytes,
                iterations: 50_000,
                HashAlgorithmName.SHA256,
                outputLength: 8);
            try
            {
                return BitConverter.ToUInt64(derived, 0);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pinBytes);
                CryptographicOperations.ZeroMemory(derived);
            }
        }
        /// <summary>
        /// Non-linear cryptographic byte extraction from a local vault with personal PIN/passphrase support.
        /// </summary>
        public static (byte[] SliceBytes, bool IsIntegrityValid) ExtractBytesFromLocalVault(
            string folder,
            string aliasName,
            int offset,
            int count,
            string excludedChars,
            string? userPin = null)
        {
            var manifest = LoadManifest(folder);
            var item = manifest.FirstOrDefault(x => x.AliasName.Equals(aliasName, StringComparison.OrdinalIgnoreCase))
                       ?? throw new FileNotFoundException($"Local vault '{aliasName}' not found. Generate local vaults in Settings first.");
            string filePath = Path.Combine(folder, item.PhysicalName);
            if (!File.Exists(filePath))
                throw new FileNotFoundException($"Physical vault file '{item.PhysicalName}' is missing.");
            byte[] data = File.ReadAllBytes(filePath);

            // Integrity check (SHA-256)
            string currentHash = Convert.ToHexStringLower(SHA256.HashData(data));
            bool isIntegrityValid = string.Equals(currentHash, item.FileHash, StringComparison.OrdinalIgnoreCase);
            long fileSize = data.Length;
            if (fileSize == 0) throw new InvalidOperationException("Vault file is empty.");
            int requestedLength = Math.Abs(count);
            if (requestedLength == 0)
                return (Array.Empty<byte>(), isIntegrityValid);
            string normalizedAlias = aliasName.Trim().ToLowerInvariant();
            bool isMasterKeyVault = normalizedAlias.Equals(MasterKeyAlias, StringComparison.OrdinalIgnoreCase);

            // Calculate the round (epoch) number based on the actual file size
            long epoch = offset >= 0
                ? offset / fileSize
                : (offset - fileSize + 1) / fileSize;

            // Separate positive and negative lengths, as well as the master key domain and ASCII vault domains
            ulong directionSalt = count >= 0 ? 0x3C6EF372FE94F82BUL : 0xBB67AE8584CAA73BUL;
            ulong domainSalt = isMasterKeyVault ? LocalMasterKeySalt : ((ulong)normalizedAlias[0] * LocalAliasPrime);
            ulong pinPepper = DerivePinPepper(userPin, normalizedAlias);

            ulong state = (ulong)offset
                        ^ (pinPepper * LocalPinPrime)
                        ^ ((ulong)epoch * LocalEpochPrime)
                        ^ domainSalt
                        ^ directionSalt;
            var excludedBytes = isMasterKeyVault
                ? new HashSet<byte>()
                : new HashSet<byte>(Encoding.ASCII.GetBytes(excludedChars ?? ""));
            var resultBytes = new List<byte>(requestedLength);
            ulong iteration = 0;
            ulong maxIterations = (ulong)Math.Max(fileSize * 4, requestedLength * 100L);

            // Non-linear extraction across the entire file with avalanche mixing and read-byte feedback
            while (resultBytes.Count < requestedLength && iteration < maxIterations)
            {
                ulong z = state + (iteration * LocalStepPrime);
                z = (z ^ (z >> 30)) * LocalMixPrime1;
                z = (z ^ (z >> 27)) * LocalMixPrime2;
                z = z ^ (z >> 31);
                long currentPos = (long)(z % (ulong)fileSize);
                byte candidateByte = data[currentPos];

                // Mix the read byte back into the state for non-linear feedback
                state ^= ((ulong)candidateByte << (int)((iteration % 8) * 8));
                if (!excludedBytes.Contains(candidateByte))
                {
                    resultBytes.Add(candidateByte);
                }
                iteration++;
            }
            if (resultBytes.Count < requestedLength)
            {
                throw new InvalidOperationException("Too many characters excluded; unable to extract requested password length.");
            }
            return (resultBytes.ToArray(), isIntegrityValid);
        }

        /// <summary>
        /// Builds a list of local vault statuses (equivalent to the /api/sv endpoint response).
        /// </summary>
        public static List<VaultStatusDto> GetLocalVaultStatuses(string folder)
        {
            var manifest = LoadManifest(folder);
            var result = new List<VaultStatusDto>();
            foreach (var item in manifest)
            {
                if (item.AliasName.Equals(MasterKeyAlias, StringComparison.OrdinalIgnoreCase))
                    continue;
                string shortName = Path.GetFileNameWithoutExtension(item.AliasName).ToUpperInvariant();
                string filePath = Path.Combine(folder, item.PhysicalName);
                string status;
                if (!File.Exists(filePath))
                {
                    status = "Missing";
                }
                else
                {
                    byte[] data = File.ReadAllBytes(filePath);
                    string currentHash = Convert.ToHexStringLower(SHA256.HashData(data));
                    status = string.Equals(currentHash, item.FileHash, StringComparison.OrdinalIgnoreCase)
                        ? "Ok"
                        : "Modified";
                }
                result.Add(new VaultStatusDto
                {
                    Name = shortName,
                    ShapeIcon = item.ShapeIcon,
                    CardIcon = item.CardIcon,
                    AnimalIcon = item.AnimalIcon,
                    Status = status
                });
            }
            return result;
        }
        public static bool IsLocalVaultReady(string? folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return false;

            var manifest = LoadManifest(folder);
            if (manifest.Count < 27)
                return false;

            return manifest.All(item => File.Exists(Path.Combine(folder, item.PhysicalName)));
        }

    }
}
