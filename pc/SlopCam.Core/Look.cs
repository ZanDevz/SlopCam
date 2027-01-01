namespace SlopCam.Core;

/// <summary>
/// The looks a photo can have. Each is one matrix for the colours, made from a few plain settings. The phone shows the same
/// ones live, so a change here belongs into PhotoLook.kt and PhotoLook.swift too.
/// </summary>
/// <param name="Saturation">1 leaves the colours alone, 0 is black and white.</param>
/// <param name="Contrast">How much further from middle grey everything moves.</param>
/// <param name="Light">Added to everything; 1 would make black white.</param>
public sealed record Look(string Name, double Saturation = 1, double Contrast = 1, double Light = 0, double Red = 1, double Green = 1, double Blue = 1)
{
    public static readonly Look[] All =
    [
        new("Original"),
        new("Vivid", 1.35, 1.12, 0.01), new("Vivid Warm", 1.35, 1.12, 0.01, 1.07, 1.01, 0.88), new("Vivid Cool", 1.35, 1.12, 0.01, 0.92, 1.0, 1.1),
        new("Dramatic", 0.82, 1.32, -0.05), new("Dramatic Warm", 0.82, 1.32, -0.05, 1.08, 1.0, 0.86), new("Dramatic Cool", 0.82, 1.32, -0.05, 0.9, 0.99, 1.1),
        new("Mono", 0, 1.06, 0.01), new("Silvertone", 0, 1.28, 0.05), new("Noir", 0, 1.65, -0.07),
    ];

    /// <summary>Three rows, for red, green and blue: shares of red, green and blue, and what is added, for colours from 0 to 1.</summary>
    public double[] Matrix()
    {
        double[] grey = [0.2126, 0.7152, 0.0722], tint = [Red, Green, Blue];
        var m = new double[12];
        for (int row = 0; row < 3; row++)
        {
            for (int c = 0; c < 3; c++) m[row * 4 + c] = tint[row] * Contrast * (grey[c] * (1 - Saturation) + (row == c ? Saturation : 0));
            m[row * 4 + 3] = tint[row] * (0.5 - 0.5 * Contrast + Light);
        }
        return m;
    }

    /// <summary>Gives a picture of blue, green, red and a spare byte this look.</summary>
    public void Apply(byte[] pixels)
    {
        if (this == All[0]) return;
        var m = Matrix().Select(x => (float)x).ToArray();
        Parallel.For(0, (pixels.Length + 65535) / 65536, part =>
        {
            for (int i = part * 65536; i < Math.Min(pixels.Length - 3, part * 65536 + 65536); i += 4)
            {
                float b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                for (int c = 0; c < 3; c++) pixels[i + 2 - c] = (byte)Math.Clamp(m[c * 4] * r + m[c * 4 + 1] * g + m[c * 4 + 2] * b + m[c * 4 + 3] * 255 + 0.5f, 0, 255);
            }
        });
    }
}
