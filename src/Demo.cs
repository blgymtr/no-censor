using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace NoCensor;

/// <summary>
/// `no-censor.exe --demo <folder>`: draws a fake screen, drives the real capture window with
/// simulated mouse input, and writes the overlay (ui.png) and the exported crop (result.png).
/// Used for the README screenshots and as a smoke test that needs no real screen.
/// </summary>
internal static class Demo
{
    public static int Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var bounds = new Rectangle(0, 0, 1280, 760);
        var shot = FakeScreen(bounds.Size);

        using var form = new CaptureForm(shot, bounds);
        form.CreateControlForTest();

        form.SimDrag(Tool.Area, new Point(300, 150), new Point(980, 560));   // pick the area
        form.SimDrag(Tool.Redact, new Point(470, 268), new Point(700, 296)); // name
        form.SimDrag(Tool.Redact, new Point(470, 318), new Point(820, 346)); // account number
        form.SimDrag(Tool.Blur, new Point(330, 400), new Point(950, 470));   // message text
        form.SimDrag(Tool.Pixelate, new Point(800, 180), new Point(950, 240)); // avatar
        form.SimDrag(Tool.Underline, new Point(470, 394), new Point(548, 399)); // amount (snaps flat)
        form.SimDrag(Tool.Arrow, new Point(700, 384), new Point(560, 381));     // points at amount
        form.SetColorForTest(2);                                                // green pen
        var ring = Enumerable.Range(0, 41)
            .Select(i => i * Math.PI * 2 / 40)
            .Select(a => new Point(405 + (int)(Math.Cos(a) * 92), 182 + (int)(Math.Sin(a) * 24)))
            .ToArray();
        form.SimStroke(Tool.Pen, ring);                                         // circle the title
        form.SetZoomForTest(true);                                              // off by default
        form.HoverForTest(new Point(509, 395));                                 // magnifier on the underline

        using (var ui = new Bitmap(bounds.Width, bounds.Height))
        {
            form.DrawToBitmap(ui, bounds);
            form.DrawToolbarForTest(ui);
            ui.Save(Path.Combine(outDir, "ui.png"), ImageFormat.Png);
        }

        using var result = form.RenderForTest();
        if (result == null) return 1;
        result.Save(Path.Combine(outDir, "result.png"), ImageFormat.Png);

        var underline = result.GetPixel(509 - 300, 394 - 150);
        var pen = result.GetPixel(405 + 92 - 300, 182 - 150);
        bool ok = result.Width == 680 && result.Height == 410 && form.MarkCount == 7
                  && result.GetPixel(470 - 300 + 5, 268 - 150 + 5).ToArgb() == Color.Black.ToArgb()
                  && underline.R > 200 && underline.G < 90
                  && pen.G > 150 && pen.R < 100;
        File.WriteAllText(Path.Combine(outDir, "check.txt"),
            (ok ? "OK" : "FAIL") + $" size={result.Width}x{result.Height} marks={form.MarkCount} underline={underline} pen={pen}");
        return ok ? 0 : 2;
    }

    private static Bitmap FakeScreen(Size size)
    {
        var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        using (var bg = new LinearGradientBrush(new Rectangle(Point.Empty, size),
                   Color.FromArgb(58, 96, 140), Color.FromArgb(120, 72, 120), 35f))
            g.FillRectangle(bg, 0, 0, size.Width, size.Height);

        var card = new Rectangle(300, 150, 680, 410);
        g.FillRectangle(Brushes.White, card);
        g.FillRectangle(new SolidBrush(Color.FromArgb(240, 242, 245)), card.X, card.Y, card.Width, 56);

        using var title = new Font("Segoe UI Semibold", 15f);
        using var label = new Font("Segoe UI", 11f);
        using var value = new Font("Segoe UI Semibold", 12f);
        using var body = new Font("Segoe UI", 11f);
        var dark = new SolidBrush(Color.FromArgb(30, 30, 30));
        var grey = new SolidBrush(Color.FromArgb(110, 110, 110));

        g.DrawString("Transfer receipt", title, dark, 330, 165);

        // "avatar"
        g.FillEllipse(new SolidBrush(Color.FromArgb(255, 170, 60)), 840, 182, 56, 56);
        g.FillEllipse(new SolidBrush(Color.FromArgb(70, 140, 220)), 862, 196, 50, 50);

        g.DrawString("Recipient", label, grey, 330, 270);
        g.DrawString("Jane Example", value, dark, 470, 268);
        g.DrawString("Account", label, grey, 330, 320);
        g.DrawString("XX00 1234 5678 9012 3456 78", value, dark, 470, 318);
        g.DrawString("Amount", label, grey, 330, 370);
        g.DrawString("1,250.00", value, dark, 470, 368);

        g.DrawString("Note: please call me at +00 555 010 0199 or write to",
            body, dark, 330, 410);
        g.DrawString("jane@example.com before Friday. Door code is 4821.", body, dark, 330, 436);

        g.DrawString("Reference 2026-12-18 · fake data for the demo", label, grey, 330, 515);
        return bmp;
    }
}
