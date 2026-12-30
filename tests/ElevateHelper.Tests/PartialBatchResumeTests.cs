using System.Text;
using ElevateHelperWinUI.Services;

namespace ElevateHelper.Tests;

public sealed class PartialBatchResumeTests
{
    [Theory]
    [InlineData(".csv", ".csv")]
    [InlineData("_elvx.csv", "_elvx.csv")]
    [InlineData(".csv", "_elvx.csv")]
    public void Create_CopiesOnlyProjectsWithoutResults_AndCommitMergesBatchRows(string existingSuffix, string newSuffix)
    {
        using TestWorkspace workspace = new();
        string folder = workspace.Path;
        File.WriteAllText(Path.Combine(folder, "Tower 01.elvx"), "one");
        File.WriteAllText(Path.Combine(folder, "Tower 02.elvx"), "two");
        File.WriteAllText(Path.Combine(folder, "Tower 01" + existingSuffix), "existing");
        File.WriteAllText(Path.Combine(folder, "batch_results.csv"), "file;folder;hc\nTower 01.elvx;.;10\n");
        PartialBatchInspection inspection = PartialBatchResume.InspectIncompleteBatch(folder);
        using PartialBatchResumeSession resume = PartialBatchResume.Create(folder, inspection)!;

        Assert.NotNull(resume);
        Assert.False(File.Exists(Path.Combine(resume.WorkingFolder, "Tower 01.elvx")));
        Assert.True(File.Exists(Path.Combine(resume.WorkingFolder, "Tower 02.elvx")));
        File.WriteAllText(Path.Combine(resume.WorkingFolder, "Tower 02" + newSuffix), "new result");
        File.WriteAllText(Path.Combine(resume.WorkingFolder, "batch_results.csv"), "file;folder;hc\nTower 02.elvx;.;20\n");

        resume.CommitAvailableOutputs(requireComplete: true);
        Assert.True(PartialBatchResume.InspectIncompleteBatch(folder).IsComplete);

        Assert.True(File.Exists(Path.Combine(folder, "Tower 02" + newSuffix)));
        Assert.Equal(
            "file;folder;hc\nTower 01.elvx;.;10\nTower 02.elvx;.;20\n",
            File.ReadAllText(Path.Combine(folder, "batch_results.csv")).Replace("\r", string.Empty));
    }

    [Fact]
    public void Inspect_DistinguishesEmptyAndCompleteBatches()
    {
        using TestWorkspace workspace = new();
        string folder = workspace.Path;
        File.WriteAllText(Path.Combine(folder, "Tower 01.elvx"), "one");
        File.WriteAllText(Path.Combine(folder, "Tower 02.elvx"), "two");

        Assert.True(PartialBatchResume.InspectIncompleteBatch(folder).CanResume);
        File.WriteAllText(Path.Combine(folder, "Tower 01_elvx.csv"), "done");
        File.WriteAllText(Path.Combine(folder, "Tower 02_elvx.csv"), "done");
        File.WriteAllText(Path.Combine(folder, "batch_results.csv"), "file;folder;hc\nTower 01.elvx;.;10\nTower 02.elvx;.;20\n");
        Assert.True(PartialBatchResume.InspectIncompleteBatch(folder).IsComplete);
    }

    [Fact]
    public void InspectIncompleteBatch_PreservesCyrillicAndRecognizesStaleResults()
    {
        using TestWorkspace workspace = new();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding cp1251 = Encoding.GetEncoding(1251);
        string firstProject = System.IO.Path.Combine(workspace.Path, "Лифт 01.elvx");
        string secondProject = System.IO.Path.Combine(workspace.Path, "Лифт 02.elvx");
        File.WriteAllText(firstProject, "one");
        File.WriteAllText(secondProject, "two");
        File.WriteAllText(System.IO.Path.Combine(workspace.Path, "Лифт 01_elvx.csv"), "done");
        File.WriteAllText(System.IO.Path.Combine(workspace.Path, "Лифт 02_elvx.csv"), "done");
        string summary = System.IO.Path.Combine(workspace.Path, "batch_results.csv");
        File.WriteAllText(summary,
            "Файл;Папка;HC\nЛифт 01.elvx;.;10\nЛифт 02.elvx;.;12\n", cp1251);
        File.SetLastWriteTimeUtc(firstProject, DateTime.UtcNow.AddMinutes(-2));
        File.SetLastWriteTimeUtc(secondProject, DateTime.UtcNow.AddMinutes(2));

        PartialBatchInspection inspection = PartialBatchResume.InspectIncompleteBatch(workspace.Path);

        Assert.True(inspection.CanResume);
        Assert.False(inspection.IsComplete);
        Assert.Single(inspection.MissingProjects);
        Assert.Equal("Лифт 02.elvx", System.IO.Path.GetFileName(inspection.MissingProjects[0]));
        Assert.Equal("Лифт 01", inspection.ExistingRows.Keys.Single());
        Assert.Equal(1251, inspection.Encoding.CodePage);
    }

    [Fact]
    public void Commit_DoesNotKeepSummaryRowWhenItsCsvIsMissing()
    {
        using TestWorkspace workspace = new();
        string folder = workspace.Path;
        File.WriteAllText(System.IO.Path.Combine(folder, "Tower 01.elvx"), "one");
        File.WriteAllText(System.IO.Path.Combine(folder, "Tower 02.elvx"), "two");
        File.WriteAllText(System.IO.Path.Combine(folder, "Tower 01_elvx.csv"), "ready");
        File.WriteAllText(System.IO.Path.Combine(folder, "batch_results.csv"), "file;folder;hc\nTower 01.elvx;.;10\n");
        PartialBatchInspection inspection = PartialBatchResume.InspectIncompleteBatch(folder);
        using PartialBatchResumeSession resume = PartialBatchResume.Create(folder, inspection)!;
        File.WriteAllText(Path.Combine(resume.WorkingFolder, "batch_results.csv"), "file;folder;hc\nTower 02.elvx;.;20\n");

        resume.CommitAvailableOutputs();

        Assert.False(File.Exists(System.IO.Path.Combine(folder, "Tower 02_elvx.csv")));
        string[] rows = File.ReadAllLines(System.IO.Path.Combine(folder, "batch_results.csv"));
        Assert.Equal(2, rows.Length);
        Assert.StartsWith("Tower 01.elvx;", rows[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Commit_OrdersStepsAndProtectsConcurrentResults(bool concurrentWrite)
    {
        using TestWorkspace workspace = new();
        string folder = workspace.Path;
        foreach (int index in new[] { 1, 2, 10 })
        {
            File.WriteAllText(Path.Combine(folder, $"A{index}.elvx"), "project");
        }
        File.WriteAllText(Path.Combine(folder, "A1_elvx.csv"), "ready");
        File.WriteAllText(Path.Combine(folder, "A10_elvx.csv"), "ready");
        string target = Path.Combine(folder, "A2_elvx.csv");
        File.WriteAllText(target, "");
        string summary = Path.Combine(folder, "batch_results.csv");
        const string original = "file;folder;hc\nA1.elvx;.;1\nA10.elvx;.;10\n";
        File.WriteAllText(summary, original);
        using var session = PartialBatchResume.Create(folder, PartialBatchResume.InspectIncompleteBatch(folder))!;
        File.WriteAllText(Path.Combine(session.WorkingFolder, "A2_elvx.csv"), "new");
        File.WriteAllText(Path.Combine(session.WorkingFolder, "batch_results.csv"),
            $"file;folder;hc\nA2.elvx;{session.WorkingFolder};2\n");

        if (concurrentWrite)
        {
            File.WriteAllText(target, "external");
            Assert.Throws<IOException>(() => session.CommitAvailableOutputs(requireComplete: true));
            Assert.Equal("external", File.ReadAllText(target));
            Assert.Equal(original, File.ReadAllText(summary));
            return;
        }

        session.CommitAvailableOutputs(requireComplete: true);
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(["file;folder;hc", "A1.elvx;.;1", $"A2.elvx;{folder};2", "A10.elvx;.;10"],
            File.ReadAllLines(summary));
    }

    private sealed class TestWorkspace : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PartialBatchResume", Guid.NewGuid().ToString("N"));
        public TestWorkspace() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
    }
}
