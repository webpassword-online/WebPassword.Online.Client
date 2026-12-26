using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WebPassword.Client
{
    public class AppSettings
    {
        // Inside the AppSettings class:
        public bool UseLocalVaults { get; set; } = false; // false = Online API, true = Local Files
        public string DefaultSaveFolder { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebPassword.Online.Client");
        public string LocalVaultsFolder { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebPassword.Online.Client", "LocalVaults");
        public string BackupFolder { get; set; } = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "WebPassword.Online.Client", "Backups");

        private static string SettingsFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string json = File.ReadAllText(SettingsFilePath, Encoding.UTF8);
                    return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                }
            }
            catch
            {
                // Return default settings if the file is corrupted
            }
            return new AppSettings();
        }

        public void Save()
        {
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(SettingsFilePath, json, new UTF8Encoding(false));
        }
    }
}
