using CampusGuard.Core.Domain.Entities;
using CampusGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace CampusGuard.Tests;

/// <summary>
/// HOUSE-1: test runs must not leak temporary folders - not into %TEMP% and
/// never into the user profile root.
/// </summary>
public sealed class TestTempRootTests
{
    [Fact]
    public void RunRoot_LivesUnderTempCampusGuardTests_NeverInTheProfileRoot()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar);
        string run = TestTempRoot.RunRoot;
        string parent = Path.GetDirectoryName(run)!;

        Assert.True(Directory.Exists(run));
        Assert.Equal(TestTempRoot.FolderName, Path.GetFileName(parent));
        Assert.NotEqual(profile, Path.GetDirectoryName(parent)!.TrimEnd(Path.DirectorySeparatorChar), StringComparer.OrdinalIgnoreCase);
        Assert.StartsWith(TestTempRoot.BaseDirectory, run, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NewDirectory_ThenTryDelete_LeavesNothingBehind()
    {
        string dir = TestTempRoot.NewDirectory("house1-dir");
        File.WriteAllText(Path.Combine(dir, "synthetic.txt"), "x");
        Directory.CreateDirectory(Path.Combine(dir, "nested"));

        Assert.StartsWith(TestTempRoot.RunRoot, dir, StringComparison.OrdinalIgnoreCase);
        Assert.True(TestTempRoot.TryDelete(dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void TryDelete_RemovesSqliteDatabaseAndItsSidecars()
    {
        string path = TestTempRoot.NewPath("house1-sqlite", ".db");
        using (var db = new SqliteFaceDatabase(NullLogger<SqliteFaceDatabase>.Instance, path))
            db.SaveCamera(new CameraDevice { Name = "HOUSE-1 synthetic", Source = "none", Enabled = false });
        Assert.True(File.Exists(path));

        Assert.True(TestTempRoot.TryDelete(path));

        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
            Assert.False(File.Exists(path + suffix), $"left behind: {Path.GetFileName(path + suffix)}");
    }

    [Fact]
    public void TryDelete_WithSiblings_RemovesEntriesSharingTheName()
    {
        string dir = TestTempRoot.NewDirectory("house1-siblings");
        string sibling = dir + "-missing-B";
        Directory.CreateDirectory(sibling);

        Assert.True(TestTempRoot.TryDelete(dir, includeSiblings: true));

        Assert.False(Directory.Exists(dir));
        Assert.False(Directory.Exists(sibling));
    }

    [Fact]
    public void TryDelete_RefusesPathsOutsideTheRunRoot()
    {
        string foreign = Path.Combine(TestTempRoot.BaseDirectory, "house1-foreign-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(foreign);
        try
        {
            Assert.False(TestTempRoot.TryDelete(foreign));
            Assert.True(Directory.Exists(foreign));
            Assert.False(TestTempRoot.TryDelete(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        }
        finally
        {
            Directory.Delete(foreign, recursive: true);
        }
    }

    [Fact]
    public void CleanupStaleRuns_RemovesOnlyRunsOlderThanTheLimit()
    {
        string baseDir = TestTempRoot.NewDirectory("house1-stale");
        try
        {
            DateTime now = DateTime.UtcNow;
            string old = Directory.CreateDirectory(Path.Combine(baseDir, "old-run")).FullName;
            string fresh = Directory.CreateDirectory(Path.Combine(baseDir, "fresh-run")).FullName;
            string kept = Directory.CreateDirectory(Path.Combine(baseDir, "current-run")).FullName;
            File.WriteAllText(Path.Combine(old, "leftover.txt"), "x");
            Directory.SetCreationTimeUtc(old, now.AddDays(-2));
            Directory.SetCreationTimeUtc(kept, now.AddDays(-3));

            int removed = TestTempRoot.CleanupStaleRuns(baseDir, now, TestTempRoot.StaleAfter, keepName: "current-run");

            Assert.Equal(1, removed);
            Assert.False(Directory.Exists(old));
            Assert.True(Directory.Exists(fresh));
            Assert.True(Directory.Exists(kept));
        }
        finally
        {
            TestTempRoot.TryDelete(baseDir);
        }
    }

    [Fact]
    public void NoTestCreatesTemporaryPathsOutsideTheRunRoot()
    {
        string testsDir = FindTestsSourceDirectory();
        // Built by concatenation so this file does not match its own scan.
        string[] forbidden = { "GetTemp" + "Path(", "GetTemp" + "FileName(" };

        var offenders = Directory.EnumerateFiles(testsDir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => !string.Equals(Path.GetFileName(f), "TestTempRoot.cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => forbidden.Any(token => File.ReadAllText(f).Contains(token, StringComparison.Ordinal)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(offenders.Count == 0,
            "Use TestTempRoot.NewDirectory/NewPath instead of the system temp APIs in: " + string.Join(", ", offenders));
    }

    private static string FindTestsSourceDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "CampusGuard.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "CampusGuard.Tests");
    }
}
