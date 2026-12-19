namespace Lod.EmailManagement.Mcp.Tests;

internal sealed class TestOptionsMonitor<TOptions>(TOptions currentValue) : IOptionsMonitor<TOptions>
{
    public TOptions CurrentValue => currentValue;

    public TOptions Get(string? name) => currentValue;

    public IDisposable? OnChange(Action<TOptions, string?> listener) => null;
}
