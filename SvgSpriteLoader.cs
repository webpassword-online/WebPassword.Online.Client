using SkiaSharp;
using Svg.Skia;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
namespace WebPassword.Client
{
    public class SvgTileItem
    {
        public string Id { get; init; } = "";
        public string GroupName { get; init; } = "";
        public string VaultName { get; set; } = "";
        public BitmapSource? Image { get; init; }
        public string DisplayLetter { get; init; } = "";
        public string Status { get; set; } = "—";
        public bool IsOk => string.Equals(Status, "Ok", StringComparison.OrdinalIgnoreCase);
        public Visibility ImageVisibility => Image != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LetterVisibility => Image == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility OkDotVisibility => IsOk ? Visibility.Visible : Visibility.Collapsed;
    }
    public static class SvgSpriteLoader
    {
        private static readonly char[] Separators = [' ', ','];
        private static readonly HashSet<string> AllowedGroups = new(StringComparer.OrdinalIgnoreCase)
        {
            "Animal",
            "Card",
            "Shape"
        };
        public static List<SvgTileItem> ParseAndRenderAll(string rawSvg, int scale = 2)
        {
            var doc = XDocument.Parse(rawSvg);
            XNamespace svgNs = doc.Root?.Name.Namespace ?? XNamespace.None;
            var originalDefsContent = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("defs", StringComparison.OrdinalIgnoreCase))
                .SelectMany(d => d.Elements())
                .Select(el => new XElement(el))
                .ToList();
            var standaloneStyles = doc.Root?.Elements()
                .Where(e => e.Name.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase))
                .Select(el => new XElement(el))
                .ToList() ?? new List<XElement>();
            var allSymbolsForDefs = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("symbol", StringComparison.OrdinalIgnoreCase))
                .Select(s => new XElement(s))
                .ToList();
            var result = new List<SvgTileItem>();
            var symbols = doc.Descendants()
                .Where(e => e.Name.LocalName.Equals("symbol", StringComparison.OrdinalIgnoreCase));
            foreach (var symbol in symbols)
            {
                string? id = symbol.Attribute("id")?.Value;
                string? viewBox = symbol.Attribute("viewBox")?.Value;
                if (string.IsNullOrEmpty(id) || !char.IsUpper(id[0])) continue;
                int dashIndex = id.IndexOf('-');
                string groupName = dashIndex > 0 ? id[..dashIndex] : "Storage Vaults";
                if (!AllowedGroups.Contains(groupName)) continue;
                string? vbWidth = null;
                string? vbHeight = null;
                if (!string.IsNullOrWhiteSpace(viewBox))
                {
                    var parts = viewBox.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 4) { vbWidth = parts[2]; vbHeight = parts[3]; }
                }
                var defsElement = new XElement(svgNs + "defs");
                defsElement.Add(originalDefsContent);
                defsElement.Add(standaloneStyles);
                defsElement.Add(allSymbolsForDefs);
                var standaloneSvg = new XElement(svgNs + "svg",
                    viewBox != null ? new XAttribute("viewBox", viewBox) : null,
                    vbWidth != null ? new XAttribute("width", vbWidth) : null,
                    vbHeight != null ? new XAttribute("height", vbHeight) : null,
                    new XAttribute("overflow", "hidden"),
                    defsElement,
                    symbol.Elements()
                );
                var bitmap = RenderToBitmapSource(standaloneSvg.ToString(), scale);
                if (bitmap != null)
                {
                    result.Add(new SvgTileItem
                    {
                        Id = id,
                        GroupName = groupName,
                        Image = bitmap
                    });
                }
            }
            return result;
        }
        private static BitmapSource? RenderToBitmapSource(string svgXml, int scale)
        {
            using var svg = new SKSvg();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(svgXml));
            svg.Load(stream);
            if (svg.Picture == null) return null;
            var bounds = svg.Picture.CullRect;
            int width = Math.Max(1, (int)(bounds.Width * scale));
            int height = Math.Max(1, (int)(bounds.Height * scale));
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var writeableBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
            writeableBitmap.Lock();
            try
            {
                using var surface = SKSurface.Create(info, writeableBitmap.BackBuffer, writeableBitmap.BackBufferStride);
                var canvas = surface.Canvas;
                canvas.Clear(SKColors.Transparent);
                canvas.Scale(scale);
                canvas.DrawPicture(svg.Picture);
                canvas.Flush();
                writeableBitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
            }
            finally { writeableBitmap.Unlock(); }
            writeableBitmap.Freeze();
            return writeableBitmap;
        }
    }
}
