using System;

namespace WebPassword.Client
{
    public class PasswordRecord
    {
        public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        public string Site { get; set; } = "";
        public string Login { get; set; } = "";
        public string FileName { get; set; } = "";
        public int Offset { get; set; }
        public int Count { get; set; } = 32;
        public string Exclude { get; set; } = "";
        public string Password { get; set; } = "";
        // New field: "Online" (default for legacy files) or "Local"
        public string VaultSource { get; set; } = ""; // "Online" or "Local"

    }
}
