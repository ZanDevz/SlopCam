namespace SlopCam.Core;

public enum FreecamState { Off, Checking, On, Missing }

/// <summary>
/// Knows whether the game's freecam is on, so that the phone never pushes an ordinary player or cursor around.
/// A program cannot ask Roblox, and reading its memory would be cheating. But Roblox hides its own mouse pointer while the
/// freecam is on, and that is visible in the picture: wag the mouse a little and look whether a pointer comes along.
/// </summary>
public sealed class FreecamGate(GameWindow game, WindowsInputSink sink)
{
    readonly SemaphoreSlim _busy = new(1);
    volatile FreecamState _state;
    bool _shiftP;
    int _pace; // how long this game needs to draw the pointer in its new place, 0 while unknown

    public FreecamState State => _state;
    public event Action? Changed;

    void Set(FreecamState s) { if (_state == s) return; _state = s; Changed?.Invoke(); }

    /// <summary>The phone asks for the freecam. Presses Shift+P unless it is on already.</summary>
    public Task EnterAsync(CancellationToken ct) => Exclusive(async () =>
    {
        if (_state == FreecamState.On || !game.Focused) return;
        Set(FreecamState.Checking);
        _pace = 0;
        // Only a pointer that was there and is gone after the key press proves anything. In first person, or in a game
        // with its own pointer, there may be none to begin with. If the freecam was on without us knowing, the first
        // press turns it off and the second on again.
        bool? before = await PointerShowsAsync(ct);
        for (int i = 0; i < 2 && before != null; i++)
        {
            await PressAsync(ct);
            bool? now = await PointerShowsAsync(ct);
            if (before == true && now == false) { Set(FreecamState.On); return; }
            before = now;
        }
        Set(game.Focused ? FreecamState.Missing : FreecamState.Off);
    });

    public Task LeaveAsync(CancellationToken ct) => Exclusive(async () =>
    {
        bool on = _state == FreecamState.On;
        Set(FreecamState.Off);
        if (on && game.Focused) await PressAsync(ct);
    });

    /// <summary>For games whose freecam has its own button: the user says that it is on.</summary>
    public void Trust() => Set(FreecamState.On);
    public void Lock() => Set(FreecamState.Off);

    /// <summary>Call often. Notices when the user presses Shift+P on the PC's own keyboard, while Roblox is in front.</summary>
    public void Watch(CancellationToken ct)
    {
        const int shift = 0x10, p = 0x50;
        bool now = game.Focused && Native.GetAsyncKeyState(shift) < 0 && Native.GetAsyncKeyState(p) < 0;
        bool pressed = now && !_shiftP;
        _shiftP = now;
        if (!pressed || _busy.CurrentCount == 0) return; // ours
        _ = Exclusive(async () =>
        {
            Set(FreecamState.Checking);
            await Task.Delay(250, ct);
            // Somebody typing a capital P in the chat changes nothing, and then the pointer still shows.
            // In doubt it stays off: a tap on the phone sorts it out.
            _pace = 0;
            Set(await PointerShowsAsync(ct) == false ? FreecamState.On : FreecamState.Off);
        });
    }

    async Task Exclusive(Func<Task> work)
    {
        if (!await _busy.WaitAsync(0)) return;
        try { await work(); }
        catch (OperationCanceledException) { Set(FreecamState.Off); }
        finally { _busy.Release(); }
    }

    async Task PressAsync(CancellationToken ct)
    {
        try
        {
            foreach (var (key, down) in new[] { (Key.Shift, true), (Key.P, true), (Key.P, false), (Key.Shift, false) })
            {
                if (down && !game.Focused) return;
                sink.Key(key, down);
                await Task.Delay(45, ct);
            }
        }
        finally { sink.Key(Key.P, false); sink.Key(Key.Shift, false); }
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
