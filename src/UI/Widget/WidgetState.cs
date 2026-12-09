namespace UsageTray;

// Lo que el widget necesita saber de la bandeja; se pide en cada uso para estar siempre al día.
internal sealed record WidgetState(ProviderState[] Providers, bool? DarkMode, WidgetLayout Layout,
    bool Refreshing, bool Configuring, bool Closing);
