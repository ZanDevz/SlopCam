namespace SlopCam.Core;

public enum FreecamState { Off, Checking, On, Missing }

/// <summary>What the phone asks for. Trust is the user's own word, where SlopCam could not tell.</summary>
public enum FreecamWish : byte { Leave = 0, Enter = 1, Check = 2, Trust = 3 }

/// <summary>How far the check is, for the phone to show.</summary>
/// <param name="Step">"", "look" (is it on already?), "keys" (trying one key after another) or "features".</param>
/// <param name="Key">The keys being tried, such as Shift+P.</param>
public readonly record struct ScanStep(string Step = "", string Key = "", double Part = 0);

/// <summary>
/// Knows whether the game's freecam is on, so that the phone never pushes an ordinary player or cursor around.
/// A program cannot ask Roblox, and reading its memory would be cheating. But it shows in the picture: nudge the mouse, and a
/// freecam turns on the spot and comes to rest slowly, while an ordinary camera turns around the player at once. Most games
/// also hide the mouse pointer in their freecam, which decides where the nudge leaves a doubt.
/// </summary>
public sealed class FreecamGate(GameWindow game, WindowsInputSink sink)
{
    /// <summary>The letters that games use together with Shift, the usual ones first.</summary>
    static readonly Key[] Letters = [Key.P, Key.L, Key.Z, Key.X, Key.C, Key.V, Key.B, Key.N, Key.M, Key.Y, Key.T, Key.K, Key.J, Key.H, Key.G, Key.F, Key.U, Key.O];

    readonly GameScan _scan = new(game, sink);
    readonly SemaphoreSlim _busy = new(1);
    CancellationTokenSource? _work;
    volatile FreecamState _state;
    bool _pressed;
    int _pace; // how long this game needs to draw the pointer in its new place, 0 while unknown
    nint _knownWindow; // the features belong to the game in this window
    GameTraits? _known;

    public FreecamState State => _state;
    public event Action? Changed;
    public ScanStep Scan { get; private set; }
    /// <summary>What this game's freecam can do.</summary>
    public GameTraits Traits { get; private set; } = new();
    /// <summary>Off for tests that only ask whether freecam is on.</summary>
    public bool FindsFeatures { get; set; } = true;
    /// <summary>The letter that worked last, perhaps before a restart; tried first.</summary>
    public Key Usual { get; set; } = Key.P;
    /// <summary>What the last check saw, for diagnostics.</summary>
    public string Saw { get; private set; } = "";

    void Set(FreecamState s) { if (s != FreecamState.Checking) Scan = default; if (_state == s) return; _state = s; Changed?.Invoke(); }
    void Show(string step, string key = "", double part = 0) => Scan = new(step, key, Math.Round(part, 2));
    static string Name(Key k) => "Shift+" + k;
    async Task<Nudged?> NudgeAsync(CancellationToken ct) { var n = await _scan.NudgeAsync(ct); Saw += $" {n?.ToString() ?? "blind"} ({_scan.Log})"; return n; }

    /// <summary>The phone asks for the freecam. Looks whether it is on already, and otherwise tries the keys that games use.</summary>
    public Task EnterAsync(CancellationToken stop) => Exclusive(stop, async ct =>
    {
        if (_state == FreecamState.On || !game.Focused) return;
        Set(FreecamState.Checking);
        Show("look");
        (_pace, Saw) = (0, "");
        var before = await NudgeAsync(ct);
        if (before == Nudged.Freecam) { await OnAsync(KnownToggle(), ct); return; }
        bool? pointer = await PointerShowsAsync(ct);
        var letters = Letters.Prepend(Usual).Distinct().ToArray();
        for (int i = 0; i < letters.Length && before != null && game.Focused; i++)
        {
            Show("keys", Name(letters[i]), (double)i / letters.Length);
            await PressAsync(letters[i], ct);
            await Task.Delay(150, ct); // some games fade over to it
            var now = await NudgeAsync(ct);
            bool on = now == Nudged.Freecam || (now == Nudged.Unsure && ((before == Nudged.Player && await NudgeAsync(ct) == Nudged.Unsure) || (pointer == true && await PointerShowsAsync(ct) == false)))
                // No turn to be seen, perhaps because there is only sky. Then the pointer alone decides, looked at twice.
                || (now == Nudged.Nothing && before == Nudged.Nothing && pointer == true && await PointerShowsAsync(ct) == false && await PointerShowsAsync(ct) == false);
            if (on) { await OnAsync(letters[i], ct); return; }
            if (now == Nudged.Nothing && before != Nudged.Nothing) await PressAsync(letters[i], ct); // it opened a menu: close that again
        }
        Set(game.Focused ? FreecamState.Missing : FreecamState.Off);
    });

    /// <summary>The user turned it on by hand and wants to know whether SlopCam sees it too.</summary>
    public Task CheckAsync(CancellationToken stop) => Exclusive(stop, async ct =>
    {
        if (_state == FreecamState.On || !game.Focused) return;
        Set(FreecamState.Checking);
        Show("look");
        (_pace, Saw) = (0, "");
        var now = await NudgeAsync(ct);
        // The user says so, and nothing speaks against it.
        bool on = now == Nudged.Freecam || (now is Nudged.Unsure or Nudged.Nothing && await PointerShowsAsync(ct) != true);
        if (on) await OnAsync(KnownToggle(), ct); else Set(FreecamState.Missing);
    });

    Key? KnownToggle() => _known != null && _knownWindow == game.Handle ? _known.Toggle : null;

    async Task OnAsync(Key? toggle, CancellationToken ct)
    {
        if (toggle is { } k) Usual = k;
        if (_known is null || _knownWindow != game.Handle || (toggle != null && _known.Toggle != toggle))
        {
            _known = null;
            Show("features");
            var found = FindsFeatures ? await _scan.TraitsAsync(toggle, p => Show("features", "", p), ct) : new(toggle);
            Saw += $" {_scan.Log}";
            (_known, _knownWindow) = (found, game.Handle);
        }
        Traits = _known;
        Trace.Write($"freecam found: {_known}; {Saw}");
        Set(game.Focused ? FreecamState.On : FreecamState.Off);
    }

    public async Task LeaveAsync(CancellationToken stop)
    {
        bool on = _state == FreecamState.On;
        try { _work?.Cancel(); } catch (ObjectDisposedException) { } // also ends a check that runs
        Set(FreecamState.Off);
        if (on && game.Focused && Traits.Toggle is { } k) await Exclusive(stop, ct => PressAsync(k, ct));
    }

    /// <summary>The user knows better: it is on.</summary>
    public void Trust() { if (_state == FreecamState.Checking) return; Traits = _known is { } k && _knownWindow == game.Handle ? k : new(null); Set(FreecamState.On); }
    public void Lock() { try { _work?.Cancel(); } catch (ObjectDisposedException) { } Set(FreecamState.Off); }

    /// <summary>Call often. Notices when the user presses this game's freecam keys on the PC's own keyboard, while Roblox is in front.</summary>
    public void Watch(CancellationToken stop)
    {
        const int shift = 0x10;
        bool now = game.Focused && Native.GetAsyncKeyState(shift) < 0 && Native.GetAsyncKeyState(Usual.ToString()[0]) < 0; // a letter's own code is its capital
        bool pressed = now && !_pressed;
        _pressed = now;
        if (!pressed || _busy.CurrentCount == 0) return; // ours
        _ = Exclusive(stop, async ct =>
        {
            Set(FreecamState.Checking);
            Show("look");
            await Task.Delay(450, ct);
            // Somebody typing a capital P in the chat changes nothing. In doubt it stays off: a tap on the phone sorts it out.
            (_pace, Saw) = (0, "");
            var seen = await NudgeAsync(ct);
            bool on = seen == Nudged.Freecam || (seen is Nudged.Unsure or Nudged.Nothing && await PointerShowsAsync(ct) == false);
            if (on) await OnAsync(Usual, ct); else Set(FreecamState.Off);
        });
    }

    async Task Exclusive(CancellationToken stop, Func<CancellationToken, Task> work)
    {
        if (!await _busy.WaitAsync(0)) return;
        using var mine = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _work = mine;
        try { await work(mine.Token); }
        catch (OperationCanceledException) { Set(FreecamState.Off); }
        finally { _work = null; _busy.Release(); }
    }

    async Task PressAsync(Key letter, CancellationToken ct)
    {
        await _scan.HoldAsync(45, ct, Key.Shift, letter);
        await Task.Delay(200, ct);
    }

    /// <returns>Null if it cannot be told, because the game went out of sight or somebody is using the mouse.</returns>
    public async Task<bool?> PointerShowsAsync(CancellationToken ct)
    {
        const int quick = 75, careful = 200, patient = 300;
        // "There is none" needs a second look. A game at 10 pictures a second needs a longer one, or its pointer is
        // simply not there yet.
        foreach (int wait in _pace == quick ? [quick, careful] : _pace == patient ? new[] { patient, patient } : [quick, patient])
        {
            bool? shows = await LookAsync(wait, ct);
            if (shows == true) _pace = wait == quick ? quick : patient;
            if (shows != false) return shows;
        }
        return false;
    }

    async Task<bool?> LookAsync(int wait, CancellationToken ct)
    {
        const int size = 44, apart = 90;
        int looks = wait < 100 ? 8 : 6;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (game.ClientArea() is not { } a || a.Width < 300 || a.Height < 300 || !Native.GetCursorPos(out var back)) return null;
            int y = a.Y + a.Height / 2, x = a.X + a.Width / 2 - apart / 2;
            var seen = new byte[2, looks][];
            bool disturbed = false;
            for (int i = 0; i < looks; i++)
            {
                int at = i % 2;
                if (!game.Focused || !sink.Point(x + at * apart, y)) return null;
                await Task.Delay(wait, ct);
                disturbed |= !Native.GetCursorPos(out var c) || Math.Abs(c.X - x - at * apart) > 4 || Math.Abs(c.Y - y) > 4;
                for (int spot = 0; spot < 2; spot++)
                {
                    if (ScreenPixels.Grab(x + spot * apart - size / 2, y - size / 2, size, size) is not { } pixels) return null;
                    seen[spot, i] = pixels;
                }
            }
            sink.Point(back.X, back.Y);
            if (Pointer(seen, looks)) return true;
            if (!disturbed) return false;
        }
        return null;
    }

    /// <summary>
    /// A pointer is what appears at each spot exactly when the mouse is there. Anything else that moves in the picture, like
    /// passing cars, does not keep to that rhythm.
    /// </summary>
    public static bool Pointer(byte[,][] seen, int looks)
    {
        int spotsWithPointer = 0;
        for (int spot = 0; spot < 2; spot++)
        {
            int n = seen[spot, 0].Length / 4, inStep = 0;
            for (int p = 0; p < n; p++)
            {
                double here = 0, away = 0, spreadHere = 0, spreadAway = 0;
                int Value(int i) => seen[spot, i][p * 4] + seen[spot, i][p * 4 + 1] + seen[spot, i][p * 4 + 2];
                for (int i = 0; i < looks; i++) if (i % 2 == spot) here += Value(i); else away += Value(i);
                here /= looks / 2; away /= looks / 2;
                for (int i = 0; i < looks; i++) if (i % 2 == spot) spreadHere += Math.Abs(Value(i) - here); else spreadAway += Math.Abs(Value(i) - away);
                double noise = (spreadHere + spreadAway) / looks;
                if (Math.Abs(here - away) > 60 + 3 * noise) inStep++;
            }
            if (inStep >= 25) spotsWithPointer++;
        }
        return spotsWithPointer == 2;
    }
}
