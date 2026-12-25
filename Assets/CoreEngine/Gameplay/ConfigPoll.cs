// ==========================================
// Assets/CoreEngine/Gameplay/ConfigPoll.cs
//
// Task 270b2: how often the per-frame hot reload looks at a config file
// (PlayerConfig.json, LightingConfig.json). Each look builds a FileInfo
// (managed garbage) and stats the file, which every play frame did for both.

public struct ConfigPoll
{
    public const float IntervalS = 0.5f;

    private float _next;
    private bool _started;

    /// True at the first call and then at most once per IntervalS of `nowS`.
    public bool Due(float nowS)
    {
        if (_started && nowS < _next && nowS >= _next - IntervalS) return false;   // a clock that jumped back is due
        _started = true;
        _next = nowS + IntervalS;
        return true;
    }
}
