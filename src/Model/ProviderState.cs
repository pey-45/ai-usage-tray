namespace UsageTray;

internal sealed class ProviderState(ProviderDefinition definition, ProviderPreference preference, ProviderQueries? queries = null)
{
    public ProviderDefinition Definition { get; } = definition;
    public ProviderPreference Preference { get; } = preference;
    public ProviderReading Reading { get; set; } = new([]);
    public DateTimeOffset? UpdatedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public ProviderQueries Queries { get; } = queries ?? new ProviderQueries();
    // Los proveedores no mostrados se siguen consultando, más despacio, para que estén al día al activarlos.
    private TimeSpan NormalInterval => TimeSpan.FromMinutes(
        Definition.Id is "claude" or "opencode" || !Preference.Enabled ? 5 : 1);
    // Tras un fallo (red aún no disponible al arrancar o al reanudar) se reintenta pronto y se espacia hasta 15 min.
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(15);
    private TimeSpan? _retry;
    public string DisplayName => Reading.IsDemo ? $"{Definition.Name} {Texts.Demo}" : Definition.Name;
    public string Status => ConnectionStatus(Reading, UpdatedAt is not null);
    public static string ConnectionStatus(ProviderReading reading, bool read) =>
        reading.Error is null && (read || reading.IsDemo) ? Texts.Connected : Texts.NotConnected;
    public bool ShouldRead(DateTimeOffset now, bool manual) => Queries.CanRead(now) && (manual || now >= DueAt);

    public void ScheduleNext(ProviderReading reading, DateTimeOffset startedAt, DateTimeOffset completedAt)
    {
        if (reading.Error is null)
        {
            _retry = null;
            DueAt = startedAt.Add(NormalInterval);
            return;
        }
        _retry = _retry is { } previous ? TimeSpan.FromTicks(Math.Min(previous.Ticks * 2, MaxRetry.Ticks)) : FirstRetry;
        DueAt = reading.RetryAt ?? completedAt.Add(_retry.Value);
    }
}

internal sealed class ProviderQueries
{
    public DateTimeOffset BlockedUntil { get; private set; }
    public bool InProgress => _inProgress;
    private bool _inProgress;

    public bool IsBlocked(DateTimeOffset now) => now < BlockedUntil;
    public bool CanRead(DateTimeOffset now) => !_inProgress && !IsBlocked(now);

    public Task<ProviderReading> ReadAsync(ProviderDefinition definition) =>
        ReadAsync(definition, ProviderSources.ReadAsync);

    internal async Task<ProviderReading> ReadAsync(ProviderDefinition definition,
        Func<ProviderDefinition, Task<ProviderReading>> source)
    {
        var now = DateTimeOffset.Now;
        if (IsBlocked(now))
            return new([], new(ErrorCode.Limited, definition.Name, RetryAt: BlockedUntil), BlockedUntil);
        if (_inProgress) return new([], new(ErrorCode.InProgress));

        _inProgress = true;
        try
        {
            var reading = await source(definition);
            if (reading.RetryAt is { } retryAt) BlockedUntil = retryAt;
            return reading;
        }
        finally { _inProgress = false; }
    }
}
