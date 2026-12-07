using CampusGuard.VisionWorker.Evaluation;

namespace CampusGuard.Tests;

/// <summary>
/// OPS-2 6b: an evaluation run deletes a subject's freshly copied enrollment
/// folder when the gallery cannot use it. A scanner holding a copied photo for a
/// moment once failed that delete (a sharing violation in FaceEvalSession.Enrol);
/// it now retries briefly, and only ever inside the run's own folder.
/// </summary>
public sealed class Rec1EvalScratchDeleteTests : IDisposable
{
    private readonly string _root = TestTempRoot.NewDirectory("REC1-scratch-delete");

    public void Dispose() => TestTempRoot.TryDelete(_root);

    [Fact]
    public void DeletesAFolderInsideTheRunRoot()
    {
        string runRoot = Path.Combine(_root, "run", "work", "Enroll");
        string folder = NewFolder(runRoot, "7_S01");

        EvalScratchDelete.DeleteFolder(runRoot, folder, wait: TimeSpan.Zero);

        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(runRoot));
    }

    [Fact]
    public void RetriesWhileAFileIsHeld_ThenDeletes()
    {
        string runRoot = Path.Combine(_root, "run", "work", "Enroll");
        string folder = NewFolder(runRoot, "7_S01");
        using var held = new FileStream(Path.Combine(folder, "001_a.png"), FileMode.Open, FileAccess.Read, FileShare.None);
        var log = new List<string>();

        // The first failure lets go of the file, as a scanner does a moment later.
        EvalScratchDelete.DeleteFolder(runRoot, folder, message => { log.Add(message); held.Dispose(); },
            attempts: 5, wait: TimeSpan.FromMilliseconds(10));

        Assert.False(Directory.Exists(folder));
        string retry = Assert.Single(log);
        Assert.Contains("attempt 1 of 5, retrying in 10 ms", retry);
        Assert.DoesNotContain(_root, retry, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("S01", retry);
    }

    [Fact]
    public void GivesUpAfterTheLastAttempt_AndThrows()
    {
        string runRoot = Path.Combine(_root, "run", "work", "Enroll");
        string folder = NewFolder(runRoot, "7_S01");
        string photo = Path.Combine(folder, "001_a.png");
        var log = new List<string>();

        using (new FileStream(photo, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() =>
                EvalScratchDelete.DeleteFolder(runRoot, folder, log.Add, attempts: 3, wait: TimeSpan.FromMilliseconds(10)));
        }

        Assert.Equal(2, log.Count);
        Assert.True(File.Exists(photo));
    }

    [Theory]
    [InlineData("")]                        // the run root itself
    [InlineData("..")]                      // its parent
    [InlineData(@"..\Enroll-other\7_S01")]  // a sibling whose name starts like the root
    [InlineData(@"7_S01\..\..\Data")]       // out through a dot-dot
    [InlineData(@"..\..\..\outside")]       // anywhere else
    public void RefusesEverythingButAFolderInsideTheRunRoot(string relative)
    {
        string runRoot = Path.Combine(_root, "run", "work", "Enroll");
        NewFolder(runRoot, "7_S01");
        string target = Path.GetFullPath(Path.Combine(runRoot, relative));
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");

        var refused = Assert.Throws<InvalidOperationException>(() =>
            EvalScratchDelete.DeleteFolder(runRoot, Path.Combine(runRoot, relative), wait: TimeSpan.Zero));

        Assert.StartsWith("Refusing to delete", refused.Message);
        Assert.True(File.Exists(Path.Combine(target, "keep.txt")));
    }

    [Fact]
    public void TheEvaluationCodeDeletesFoldersOnlyThroughTheGuardedRetry()
    {
        string evaluation = Path.Combine(RepoRoot(), "CampusGuard.VisionWorker", "Evaluation");
        var offenders = Directory.GetFiles(evaluation, "*.cs")
            .Where(f => !f.EndsWith("EvalScratchDelete.cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => File.ReadAllText(f).Contains("Directory.Delete(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        Assert.Empty(offenders);
        Assert.Contains("EvalScratchDelete.DeleteFolder(_options.EnrollRoot,",
            File.ReadAllText(Path.Combine(evaluation, "FaceEvalSession.cs")));
    }

    private static string NewFolder(string runRoot, string name)
    {
        string folder = Path.Combine(runRoot, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "001_a.png"), "not an image");
        File.WriteAllText(Path.Combine(folder, "002_b.png"), "not an image");
        return folder;
    }

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "CampusGuard.slnx")))
            current = current.Parent;
        Assert.NotNull(current);
        return current!.FullName;
    }
}
