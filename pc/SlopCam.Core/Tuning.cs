namespace SlopCam.Core;

/// <summary>
/// How a game's freecam answers to the mouse at 60 fps; see <see cref="FrameMeter"/> for other rates. The defaults are what Roblox's own freecam measures at 60 fps;
/// <see cref="Calibrator"/> finds the values of the game that is really running.
/// </summary>
/// <param name="CountsPerDegree">Mouse counts for one degree of yaw at the normal field of view.</param>
/// <param name="FovPerNotch">Degrees of field of view for one wheel notch, at the normal field of view.</param>
/// <param name="LagSeconds">How far the camera trails behind a steady turn.</param>
/// <param name="PerPicture">Whether the same mouse movement does less at a higher frame rate. True for the copies that most
/// games carry; Roblox's own latest freecam counts per second instead.</param>
public record Tuning(double CountsPerDegree = 2.67, double FovPerNotch = 2.5, double LagSeconds = 0.32, bool PerPicture = true)
{
    /// <summary>
    /// Roblox's newest freecam, the one with C and Z for tilting. It is the same in every game and was measured in Roblox Studio,
    /// so there is nothing to find out: 3/8 of a degree for each count and 5 degrees for each notch, at any frame rate.
    /// </summary>
    public static readonly Tuning Newest = new(8 / 3.0, 5, 1 / Math.PI, false);
    /// <summary>The frame rate that all values are meant for.</summary>
    public const double UsualFps = 60;
    /// <summary>How much more input the freecam needs at this frame rate than at the usual one.</summary>
    public double EffortAt(double fps) => PerPicture ? fps / UsualFps : 1;
    const double NormalFov = 70;
    static double Tan(double fov) => Math.Tan(fov * Math.PI / 360);

    /// <summary>The field of view that shows things this many doublings larger.</summary>
    public static double FovAt(double zoomLog2) =>
        Math.Clamp(2 * Math.Atan(Tan(NormalFov) / Math.Pow(2, zoomLog2)) * 180 / Math.PI, 1, 120);

    /// <summary>The zoom, in doublings, that this much <see cref="Effort"/> leads to.</summary>
    public static double ZoomOf(double effort)
    {
        double near = 1, far = 120;
        for (int i = 0; i < 40; i++) { double mid = (near + far) / 2; if (Effort(mid) > effort) near = mid; else far = mid; }
        return Math.Log2(Tan(NormalFov) / Tan((near + far) / 2));
    }

    /// <summary>The freecam divides turning and zooming by this, so that both get finer when zoomed in.</summary>
    public static double Slowdown(double fov) => Math.Sqrt(Tan(NormalFov) / Tan(fov));

    /// <summary>Wheel notches from the normal view to this field of view; positive zooms in.</summary>
    public double NotchesTo(double fov) => Effort(fov) / FovPerNotch;

    /// <summary>Degrees of field of view the wheel would have to cover if there were no slowdown.</summary>
    public static double Effort(double fov)
    {
        const int steps = 32; // Simpson's rule
        double h = (NormalFov - fov) / steps, sum = Slowdown(fov) + Slowdown(NormalFov);
        for (int i = 1; i < steps; i++) sum += Slowdown(fov + i * h) * (i % 2 == 1 ? 4 : 2);
        return sum * h / 3;
    }
}
