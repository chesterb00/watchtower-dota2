using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

// FakeDota: a borderless window titled "Dota 2" at the top-left of the primary screen, showing a picture
// (e.g. a draft screenshot) or a dark background, for measuring Watchtower without the game. Closes itself.
//
//   FakeDota [--image <file>] [--width 1920] [--height 1080] [--seconds 60]

var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i].StartsWith("--", StringComparison.Ordinal))
    {
        options[args[i][2..]] = args[++i];
    }
}

ApplicationConfiguration.Initialize();
var width = int.Parse(options.GetValueOrDefault("width") ?? "1920", CultureInfo.InvariantCulture);
var height = int.Parse(options.GetValueOrDefault("height") ?? "1080", CultureInfo.InvariantCulture);
var seconds = int.Parse(options.GetValueOrDefault("seconds") ?? "60", CultureInfo.InvariantCulture);
using var form = new Form
{
    Text = "Dota 2",
    FormBorderStyle = FormBorderStyle.None,
    StartPosition = FormStartPosition.Manual,
    Bounds = new Rectangle(Screen.PrimaryScreen!.Bounds.X, Screen.PrimaryScreen.Bounds.Y, width, height),
    BackColor = Color.FromArgb(22, 26, 32),
    ShowInTaskbar = true,
};
if (options.GetValueOrDefault("image") is { } image)
{
    form.Controls.Add(new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.StretchImage, Image = Image.FromFile(image) });
}

using var close = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
close.Tick += (_, _) => form.Close();
close.Start();
form.Shown += (_, _) => form.Activate();
Application.Run(form);
