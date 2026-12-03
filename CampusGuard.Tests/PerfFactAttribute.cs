namespace CampusGuard.Tests;

/// <summary>
/// Opt-in performance measurement. The default <c>dotnet test</c> run skips
/// every [PerfFact] (they take minutes and their numbers are machine-specific);
/// the harness only runs when the operator asks for it explicitly:
///
///   $env:CAMPUSGUARD_PERF = '1'
///   dotnet test CampusGuard.Tests --filter "Category=Perf" --logger "console;verbosity=detailed"
///
/// Pair it with [Trait("Category", "Perf")] on the class so the filter above
/// (and its negation, Category!=Perf) select exactly these tests.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class PerfFactAttribute : FactAttribute
{
    public const string EnableVariable = "CAMPUSGUARD_PERF";

    public PerfFactAttribute()
    {
        string? enabled = Environment.GetEnvironmentVariable(EnableVariable);
        if (!string.Equals(enabled, "1", StringComparison.Ordinal))
        {
            Skip = $"Perf harness is opt-in: set {EnableVariable}=1 and run with --filter Category=Perf.";
        }
    }
}
