using System.Text.Json;
using System.Xml.Linq;
using ElevateHelperWinUI.Models;
using ElevateHelperWinUI.Services;

namespace ElevateHelper.Tests;

public sealed class BatchRecoveryTests
{
    [Theory]
    [InlineData(".csv", "", 4)]
    [InlineData(".csv", "")]
    [InlineData("_elvx.csv", "")]
    [InlineData(".csv", ".elvx")]
    [InlineData("_elvx.csv", ".elvx")]
    public void CompleteOfficeBatch13_DoesNotPromptForRecovery(string suffix, string extension, int delay = 0)
    {
        using TestWorkspace workspace = new();
        workspace.WriteManifest(BuildingType.Office, false, 13, DateTime.UtcNow.AddHours(-1));
        string seed = workspace.CreateSampleElvx("Project01.elvx");
        string folder = Directory.CreateDirectory(Path.Combine(workspace.Path, "morning")).FullName;
        string[] stems = Enumerable.Range(1, 13).Select(i => $"Project{i:00}").ToArray();
        foreach (string stem in stems)
        {
            File.Copy(seed, Path.Combine(folder, stem + ".elvx"));
            File.WriteAllText(Path.Combine(folder, stem + suffix), "result");
        }
        File.WriteAllLines(Path.Combine(folder, "batch_results.csv"),
            stems.Select(stem => $"{stem}{extension};.;10").Prepend("FileName;Folder;HC"));
        if (delay > 0)
        {
            File.SetLastWriteTimeUtc(Path.Combine(folder, "Project13.elvx"),
                File.GetLastWriteTimeUtc(Path.Combine(folder, "Project13" + suffix)).AddSeconds(delay));
        }
        ElevateScenarioStateService state = new();
        state.Save(folder, state.CreateFingerprint(seed, "Project01.elvx", "Morning", 13),
            stems.Select(stem => stem + ".elvx").ToList());

        Assert.Null(CreateService().InspectIncompleteBatch(workspace.Path, BuildingType.Office, false));
    }

    [Fact]
    public void InspectIncompleteBatch_CountsFreshResultsAcrossCompletedAndPartialOfficeScenarios()
    {
        using TestWorkspace workspace = new();
        DateTime startedAt = DateTime.UtcNow.AddMinutes(-10);
        workspace.WriteManifest(BuildingType.Office, includeLunchPeak: true, copiesCount: 2, startedAt);
        workspace.AddScenario("morning", startedAt, resultCount: 2, batchResults: true);
        workspace.AddScenario("lunch", startedAt, resultCount: 1, batchResults: true);
        workspace.AddOfficeScenarioState("morning", "Morning", copiesCount: 2);
        workspace.AddOfficeScenarioState("lunch", "Lunch", copiesCount: 2);

        var result = CreateService().InspectIncompleteBatch(
            workspace.Path,
            BuildingType.Office,
            includeLunchPeak: true);

        Assert.Equal((3, 4, true), result);
    }

    [Fact]
    public void InspectIncompleteBatch_DoesNotCountStaleOrEmptyCsvFiles()
    {
        using TestWorkspace workspace = new();
        DateTime startedAt = DateTime.UtcNow.AddMinutes(-10);
        workspace.WriteManifest(BuildingType.Residence, includeLunchPeak: false, copiesCount: 2, startedAt);
        workspace.AddScenario(".", startedAt.AddMinutes(-5), resultCount: 1, batchResults: true);
        workspace.WriteGeneratedCopyManifest("Project02.elvx");
        File.SetLastWriteTimeUtc(
            System.IO.Path.Combine(workspace.Path, "Project01_elvx.csv"),
            startedAt.AddMinutes(-10));
        string emptyCsv = System.IO.Path.Combine(workspace.Path, "Project02_elvx.csv");
        File.WriteAllText(emptyCsv, string.Empty);
        File.SetLastWriteTimeUtc(emptyCsv, startedAt);

        var result = CreateService().InspectIncompleteBatch(
            workspace.Path,
            BuildingType.Residence,
            includeLunchPeak: false);

        Assert.Equal((0, 2, true), result);
    }

    [Fact]
    public void InspectIncompleteBatch_PreservesOutputsFromEarlierInterruptedAttempt()
    {
        using TestWorkspace workspace = new();
        DateTime firstStartedAt = DateTime.UtcNow.AddMinutes(-30);
        DateTime retryStartedAt = DateTime.UtcNow.AddMinutes(-5);
        workspace.WriteManifest(BuildingType.Residence, includeLunchPeak: false, copiesCount: 2, firstStartedAt);
        workspace.AddScenario(".", firstStartedAt, resultCount: 1, batchResults: true);
        workspace.WriteGeneratedCopyManifest("Project02.elvx");
        workspace.WriteManifest(BuildingType.Residence, includeLunchPeak: false, copiesCount: 2, retryStartedAt);

        var result = CreateService().InspectIncompleteBatch(
            workspace.Path,
            BuildingType.Residence,
            includeLunchPeak: false);

        Assert.Equal((1, 2, true), result);
    }

    [Fact]
    public void InspectIncompleteBatch_ReturnsRestartOnlyWhenExpectedProjectFilesAreMissing()
    {
        using TestWorkspace workspace = new();
        DateTime startedAt = DateTime.UtcNow.AddMinutes(-10);
        workspace.WriteManifest(BuildingType.Residence, includeLunchPeak: false, copiesCount: 2, startedAt);
        workspace.AddScenario(".", startedAt, resultCount: 1, batchResults: true);
        workspace.WriteGeneratedCopyManifest("Project02.elvx");
        File.Delete(System.IO.Path.Combine(workspace.Path, "Project02.elvx"));

        var result = CreateService().InspectIncompleteBatch(
            workspace.Path,
            BuildingType.Residence,
            includeLunchPeak: false);

        Assert.Equal((1, 2, false), result);
    }

    [Fact]
    public void InspectIncompleteBatch_DoesNotOfferCompletedOrMismatchedRuns()
    {
        using TestWorkspace workspace = new();
        DateTime startedAt = DateTime.UtcNow.AddMinutes(-10);
        workspace.WriteManifest(BuildingType.Residence, includeLunchPeak: false, copiesCount: 1, startedAt,
            status: ElevateRunManifestStatus.Completed);
        workspace.AddScenario(".", startedAt, resultCount: 1, batchResults: true);

        Assert.Null(CreateService().InspectIncompleteBatch(
            workspace.Path,
            BuildingType.Residence,
            includeLunchPeak: false));
        Assert.Null(CreateService().InspectIncompleteBatch(
            workspace.Path,
            BuildingType.Office,
            includeLunchPeak: false));
    }

    [Fact]
    public async Task RestartBatchAsync_RebuildsSelectedOfficeScenarios()
    {
        using TestWorkspace workspace = new();
        workspace.CreateSampleElvx("Project01.elvx");
        OfficeLauncher launcher = new();
        ElevateProcessingService service = new(launcher);

        ProcessingResult initial = await service.RunAsync(workspace.Path, BuildingType.Office, false);
        Assert.True(initial.Success, initial.Message);
        launcher.Calls.Clear();
        string morning = System.IO.Path.Combine(workspace.Path, "morning");
        string summary = System.IO.Path.Combine(morning, "batch_results.csv");
        File.WriteAllText(summary, "previous results");
        foreach (string project in Directory.GetFiles(morning, "*.elvx"))
        {
            File.WriteAllText(System.IO.Path.ChangeExtension(project, null) + "_elvx.csv", "previous result");
        }
        Assert.True(ElevateLauncherService.HasCompletedScenarioOutputs(morning, 13));

        ProcessingResult result = await service.RestartBatchAsync(
            workspace.Path,
            BuildingType.Office,
            includeLunchPeak: false,
            morningProgress: null,
            lunchProgress: null,
            CancellationToken.None);

        Assert.True(result.Success, result.Message);
        Assert.Equal([(workspace.Path, false)], launcher.Calls);
        Assert.False(File.Exists(summary));
        Assert.Empty(Directory.GetFiles(morning, "*_elvx.csv"));
        Assert.Equal(13, Directory.GetFiles(System.IO.Path.Combine(workspace.Path, "morning"), "*.elvx").Length);
        Assert.False(Directory.Exists(System.IO.Path.Combine(workspace.Path, "lunch")));
    }

    private static ElevateProcessingService CreateService() => new(new ElevateLauncherService());

    private sealed class OfficeLauncher : IElevateLauncherService
    {
        public List<(string Path, bool IncludeLunchPeak)> Calls { get; } = [];

        public Task LaunchResidenceAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task LaunchOfficeAsync(
            string path,
            bool includeLunchPeak,
            CancellationToken cancellationToken = default)
        {
            Calls.Add((path, includeLunchPeak));
            return Task.CompletedTask;
        }
    }

    private sealed class TestWorkspace : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "ElevateHelperBatchRecoveryTests", Guid.NewGuid().ToString("N"));

        public TestWorkspace() => Directory.CreateDirectory(Path);

        public string CreateSampleElvx(string fileName)
        {
            string filePath = System.IO.Path.Combine(Path, fileName);
            XDocument xml = new(
                new XElement("Project",
                    new XElement("JobData", new XAttribute("JobTitle", "Test Project")),
                    new XElement("BuildingData", new XAttribute("BuildingType", "1")),
                    new XElement("PassengerData",
                        new XElement("Standard", new XElement("HandlingCapacity", "1")),
                        new XElement("Traffic",
                            new XElement("Period",
                                new XAttribute("Id", "0"),
                                new XAttribute("TotalArrivalRate", "1"),
                                new XAttribute("SplitUp", "0"),
                                new XAttribute("SplitDown", "0"),
                                new XAttribute("SplitInterfloor", "0")))),
                    new XElement("ElevatorData",
                        new XElement("Advanced",
                            new XElement("Configuration",
                                new XElement("Car", new XAttribute("Id", "1"), new XAttribute("FloorAreaM2", "10.5")))))));
            xml.Save(filePath);
            return filePath;
        }

        public void WriteManifest(
            BuildingType buildingType,
            bool includeLunchPeak,
            int copiesCount,
            DateTime startedAt,
            string status = ElevateRunManifestStatus.Failed)
        {
            ElevateRunManifest manifest = new()
            {
                RunId = Guid.NewGuid().ToString("N"),
                StartedAtUtc = new DateTimeOffset(startedAt, TimeSpan.Zero),
                UpdatedAtUtc = DateTimeOffset.UtcNow,
                Status = status,
                WorkingFolder = Path,
                BuildingType = buildingType,
                IncludeLunchPeak = includeLunchPeak,
                CopiesCount = copiesCount,
            };
            File.WriteAllText(
                ElevateRunManifestService.GetManifestPath(Path),
                JsonSerializer.Serialize(manifest));
        }

        public void AddScenario(string scenario, DateTime startedAt, int resultCount, bool batchResults)
        {
            string scenarioPath = scenario == "." ? Path : System.IO.Path.Combine(Path, scenario);
            Directory.CreateDirectory(scenarioPath);
            for (int index = 1; index <= 2; index++)
            {
                string projectPath = System.IO.Path.Combine(scenarioPath, $"Project{index:00}.elvx");
                File.WriteAllText(projectPath, "<Project />");
                File.SetLastWriteTimeUtc(projectPath, startedAt);
                if (index <= resultCount)
                {
                    string csvPath = System.IO.Path.Combine(scenarioPath, $"Project{index:00}_elvx.csv");
                    File.WriteAllText(csvPath, "result");
                    File.SetLastWriteTimeUtc(csvPath, startedAt);
                }
            }

            if (batchResults)
            {
                string resultPath = System.IO.Path.Combine(scenarioPath, "batch_results.csv");
                string rows = string.Join(
                    string.Empty,
                    Enumerable.Range(1, resultCount).Select(index => $"Project{index:00}.elvx;.;10\n"));
                File.WriteAllText(resultPath, $"file;folder;hc\n{rows}");
                File.SetLastWriteTimeUtc(resultPath, startedAt);
            }
        }

        public void AddOfficeScenarioState(string scenario, string peak, int copiesCount)
        {
            string sourcePath = System.IO.Path.Combine(Path, "Project01.elvx");
            if (!File.Exists(sourcePath))
            {
                File.WriteAllText(sourcePath, "source");
            }

            string scenarioPath = System.IO.Path.Combine(Path, scenario);
            ElevateScenarioStateService stateService = new();
            ElevateScenarioFingerprint fingerprint = stateService.CreateFingerprint(
                sourcePath,
                "Project01.elvx",
                peak,
                copiesCount);
            stateService.Save(
                scenarioPath,
                fingerprint,
                ["Project01.elvx", "Project02.elvx"]);
        }

        public void WriteGeneratedCopyManifest(params string[] fileNames)
        {
            File.WriteAllLines(
                System.IO.Path.Combine(Path, ".elevate-helper.generated-copies.txt"),
                fileNames);
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
