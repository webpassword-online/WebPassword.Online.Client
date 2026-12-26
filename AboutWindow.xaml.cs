using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Navigation;
namespace WebPassword.Client
{
    public partial class AboutWindow : Window
    {
        public AboutWindow(ImageSource? appIcon = null)
        {
            InitializeComponent();
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            string versionStr = version != null
                ? $"{version.Major}.{version.Minor}.{version.Build}"
                : "1.0.0";
            VersionText.Text = $"Version {versionStr} (.NET {Environment.Version.Major})";
        }
        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to open link:\n{ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            e.Handled = true;
        }
        private void CopyInfoButton_Click(object sender, RoutedEventArgs e)
        {
            string info = $"WebPassword.Online.Client — {VersionText.Text}\nhttps://webpassword.online";
            Clipboard.SetText(info);
        }
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
