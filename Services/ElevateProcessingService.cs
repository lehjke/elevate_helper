using System.Globalization;
using System.Text;
using System.Xml.Linq;
using ElevateHelperWinUI.Models;

namespace ElevateHelperWinUI.Services;

public sealed class ElevateProcessingService : IElevateProcessingService
{
    private const string GeneratedCopiesManifestFileName = ".elevate-helper.generated-copies.txt";
    private readonly IElevateLauncherService launcherService;
    private readonly ElevateRunManifestService runManifestService;
    private readonly ElevateWorkflowRunner workflowRunner;
    private readonly ElevateScenarioStateService scenarioStateService;
    private readonly Action<XDocument, string>? writeTemporaryXmlFile;

    public ElevateProcessingService()
        : this(new ElevateLauncherService())
    {
    }

    public ElevateProcessingService(IElevateLauncherService launcherService)
        : this(launcherService, writeTemporaryXmlFile: null)
    {
    }

    internal ElevateProcessingService(
        IElevateLauncherService launcherService,
        Action<XDocument, string>? writeTemporaryXmlFile)
    {
        this.launcherService = launcherService;
        this.writeTemporaryXmlFile = writeTemporaryXmlFile;
        runManifestService = new ElevateRunManifestService();
        workflowRunner = new ElevateWorkflowRunner(runManifestService);
        scenarioStateService = new ElevateScenarioStateService();
    }

    public void SetElevateWindowsHidden(bool hidden)
    {
        launcherService.SetWindowsHidden(hidden);
    }

    public Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        return launcherService.ShutdownAsync(cancellationToken);
    }

    public Task<(int TerminatedCount, IReadOnlyList<string> Errors)> TerminateAllElevateProcessesAsync(
        CancellationToken cancellationToken = default) => launcherService.TerminateAllElevateProcessesAsync(cancellationToken);

    public int GetDefaultCopies(BuildingType buildingType)
    {
        return buildingType switch
        {
            BuildingType.Residence => 8,
            BuildingType.Office => 13,
            BuildingType.Hotel => 13,
            _ => throw new ArgumentOutOfRangeException(nameof(buildingType), buildingType, "Unknown building type."),
        };
    }

    public IReadOnlyList<ElevateRunManifest> GetRunHistory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return [];
        }

        return runManifestService.GetHistory(path);
    }

    public Task<ProcessingResult> RunAsync(
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(path, buildingType, includeLunchPeak, progress: null, cancellationToken);
    }

    public Task<ProcessingResult> RunAsync(
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? progress,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(path, buildingType, includeLunchPeak, progress, progress, cancellationToken);
    }

    public async Task<ProcessingResult> RunAsync(
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        CancellationToken cancellationToken = default)
    {
        int copiesCount = GetDefaultCopies(buildingType);
        return await RunAsync(copiesCount, path, buildingType, includeLunchPeak, morningProgress, lunchProgress, cancellationToken);
    }

    public async Task<ProcessingResult> RunAsync(
        int copiesCount,
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        CancellationToken cancellationToken = default)
    {
        return await RunAsync(copiesCount, path, buildingType, includeLunchPeak, progress: null, cancellationToken);
    }

    public Task<ProcessingResult> RunAsync(
        int copiesCount,
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? progress,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(copiesCount, path, buildingType, includeLunchPeak, progress, progress, cancellationToken);
    }

    public Task<ProcessingResult> RunAsync(
        int copiesCount,
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        CancellationToken cancellationToken = default)
    {
        return RunPreparedBatchAsync(copiesCount, path, buildingType, includeLunchPeak,
            morningProgress, lunchProgress, cancellationToken, forceRebuild: false);
    }

    internal Task<ProcessingResult> RestartBatchAsync(
        string path, BuildingType buildingType, bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        CancellationToken cancellationToken)
    {
        return RunPreparedBatchAsync(GetDefaultCopies(buildingType), path, buildingType, includeLunchPeak,
            morningProgress, lunchProgress, cancellationToken, forceRebuild: true);
    }

    private async Task<ProcessingResult> RunPreparedBatchAsync(
        int copiesCount, string path, BuildingType buildingType, bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        CancellationToken cancellationToken, bool forceRebuild)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ProcessingResult.Fail("Path to Elevate files is empty.");
        }

        if (!Directory.Exists(path))
        {
            return ProcessingResult.Fail($"Path does not exist: {path}");
        }

        ElevateWorkflowRunRequest request = new(path, buildingType, includeLunchPeak, copiesCount);
        return await workflowRunner.RunAsync(
            request,
            BuildWorkflowSteps(
                copiesCount,
                path,
                buildingType,
                includeLunchPeak,
                morningProgress,
                lunchProgress,
                forceRebuild),
            cancellationToken);
    }

    internal (int Completed, int Total, bool CanResume)? InspectIncompleteBatch(
        string path,
        BuildingType buildingType,
        bool includeLunchPeak)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path) ||
            buildingType is not (BuildingType.Office or BuildingType.Residence or BuildingType.Hotel))
        {
            return null;
        }

        ElevateRunManifest? manifest = runManifestService.GetLatest(path);
        if (manifest is null ||
            string.Equals(manifest.Status, ElevateRunManifestStatus.Completed, StringComparison.OrdinalIgnoreCase) ||
            manifest.BuildingType != buildingType ||
            (buildingType == BuildingType.Office && manifest.IncludeLunchPeak != includeLunchPeak) ||
            manifest.CopiesCount < 1 ||
            manifest.StartedAtUtc == default)
        {
            return null;
        }

        List<string> scenarioPaths = buildingType == BuildingType.Office
            ? includeLunchPeak
                ? [Path.Combine(path, "morning"), Path.Combine(path, "lunch")]
                : [Path.Combine(path, "morning")]
            : [path];
        if (manifest.CopiesCount > int.MaxValue / scenarioPaths.Count) return null;
        int total = manifest.CopiesCount * scenarioPaths.Count;
        int completed = 0;
        bool canResume = true;
        HashSet<string> tracked = GetTrackedGeneratedCopyFileNames(path);
        string[] seeds = GetElvxFiles(path).Where(name => !tracked.Contains(name)).ToArray();
        bool fullSet = true;

        foreach (string scenarioPath in scenarioPaths)
        {
            if (!Directory.Exists(scenarioPath))
            {
                fullSet = false;
                canResume = false;
                continue;
            }

            PartialBatchInspection batch = PartialBatchResume.InspectIncompleteBatch(scenarioPath);
            completed += batch.Projects.Count - batch.MissingProjects.Count;
            fullSet &= batch.HasFullResultSet && batch.Projects.Count == manifest.CopiesCount;
            if (seeds.Length != 1 || !batch.CanResume || batch.Projects.Count != manifest.CopiesCount)
            {
                canResume = false;
                continue;
            }

            try
            {
                string seed = seeds[0];
                string sourcePath = Path.Combine(path, seed);
                List<string> expected = BuildScenarioProjectFileNames(seed, manifest.CopiesCount);
                HashSet<string> names = new(expected, StringComparer.OrdinalIgnoreCase);
                if (!names.SetEquals(batch.Projects.Select(file => Path.GetFileName(file))))
                {
                    canResume = false;
                    continue;
                }

                if (buildingType == BuildingType.Office)
                {
                    string peak = Path.GetFileName(scenarioPath) == "lunch" ? "Lunch" : "Morning";
                    ElevateScenarioFingerprint fingerprint = scenarioStateService.CreateFingerprint(
                        sourcePath, seed, peak, manifest.CopiesCount);
                    canResume &= scenarioStateService.IsCurrent(scenarioPath, fingerprint) &&
                        names.SetEquals(scenarioStateService.GetManagedFiles(scenarioPath));
                }
                else
                {
                    canResume &= tracked.SetEquals(expected.Skip(1)) && CopiesMatchSource(path, expected);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or
                UnauthorizedAccessException or System.Xml.XmlException)
            {
                canResume = false;
            }
        }

        if (fullSet && canResume) return null;
        return (fullSet ? total : Math.Min(completed, total), total, canResume);
    }

    private static bool CopiesMatchSource(string path, IReadOnlyList<string> expected)
    {
        // Residential and hotel runs only change the handling capacity in each generated copy.
        XDocument source = LoadXml(Path.Combine(path, expected[0]));
        for (int i = 1; i < expected.Count; i++)
        {
            SetHandlingCapacity(source, i + 1);
            if (!XNode.DeepEquals(source.Root, LoadXml(Path.Combine(path, expected[i])).Root))
            {
                return false;
            }
        }

        return true;
    }

    public Task<ProcessingResult> RetryLastFailedRunAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        return RetryLastFailedRunAsync(path, progress: null, cancellationToken);
    }

    public Task<ProcessingResult> RetryLastFailedRunAsync(
        string path,
        IProgress<ElevateProgressInfo>? progress,
        CancellationToken cancellationToken = default)
    {
        return RetryLastFailedRunAsync(path, progress, progress, cancellationToken);
    }

    public async Task<ProcessingResult> RetryLastFailedRunAsync(
        string path,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return ProcessingResult.Fail("Path to Elevate files is empty.");
        }

        if (!Directory.Exists(path))
        {
            return ProcessingResult.Fail($"Path does not exist: {path}");
        }

        ElevateRunManifest? latestRun = runManifestService.GetLatest(path);
        if (latestRun is null)
        {
            return ProcessingResult.Fail("No Elevate run history found to retry.");
        }

        if (!latestRun.Status.Equals(ElevateRunManifestStatus.Failed, StringComparison.OrdinalIgnoreCase))
        {
            return ProcessingResult.Fail("Last Elevate run is not failed.");
        }

        return await RunExistingBatchAsync(
            path,
            latestRun.BuildingType,
            latestRun.IncludeLunchPeak,
            morningProgress,
            lunchProgress,
            cancellationToken);
    }

    public Task<ProcessingResult> RunExistingBatchAsync(
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Task.FromResult(ProcessingResult.Fail("Path to Elevate files is empty."));
        }

        if (!Directory.Exists(path))
        {
            return Task.FromResult(ProcessingResult.Fail($"Path does not exist: {path}"));
        }

        if (buildingType is not (BuildingType.Office or BuildingType.Residence or BuildingType.Hotel))
        {
            return Task.FromResult(ProcessingResult.Fail($"Unknown building type: {buildingType}"));
        }

        int copiesCount = ResolveExistingCopiesCount(path, buildingType);
        ElevateWorkflowRunRequest request = new(path, buildingType, includeLunchPeak, copiesCount);
        IReadOnlyList<ElevateWorkflowStep> steps =
        [
            new(
                ElevateRunManifestStepNames.ValidateInputs,
                "validate existing batch files",
                _ => Task.FromResult(
                    ValidateExistingBatch(path, buildingType, includeLunchPeak, copiesCount))),
            new(
                ElevateRunManifestStepNames.RetryExistingBatch,
                "run existing Elevate batch",
                async token =>
                {
                    if (buildingType == BuildingType.Office)
                    {
                        await launcherService.LaunchExistingOfficeAsync(
                            path,
                            includeLunchPeak,
                            morningProgress,
                            lunchProgress,
                            token);
                    }
                    else
                    {
                        await launcherService.LaunchExistingResidenceAsync(path, morningProgress, token);
                    }

                    return ElevateWorkflowStepResult.Completed();
                }),
            new(
                ElevateRunManifestStepNames.CollectArtifacts,
                "collect retry artifacts",
                _ =>
                {
                    CollectAreas(path, buildingType, includeLunchPeak);
                    return Task.FromResult(
                        ElevateWorkflowStepResult.Completed(
                            CollectRunArtifacts(path, buildingType, includeLunchPeak).ToList()));
                }),
        ];

        return workflowRunner.RunAsync(request, steps, cancellationToken);
    }

    public async Task<ProcessingResult> RunExistingScenarioAsync(
        string scenarioPath,
        IProgress<ElevateProgressInfo>? progress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(scenarioPath))
        {
            return ProcessingResult.Fail("Path to Elevate files is empty.");
        }

        if (!Directory.Exists(scenarioPath))
        {
            return ProcessingResult.Fail($"Path does not exist: {scenarioPath}");
        }

        try
        {
            await launcherService.LaunchExistingResidenceAsync(scenarioPath, progress, cancellationToken);
            return ProcessingResult.Ok();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ProcessingResult.Fail(ex.Message, ex);
        }
    }

    public void RecordReportOutcome(string path, bool success, string? message = null)
    {
        runManifestService.RecordExternalStep(
            path,
            ElevateRunManifestStepNames.GenerateReport,
            success,
            message);
    }

    private int ResolveExistingCopiesCount(string path, BuildingType buildingType)
    {
        ElevateRunManifest? latestRun = runManifestService.GetLatest(path);
        if (latestRun?.CopiesCount > 0)
        {
            return latestRun.CopiesCount;
        }

        string filesPath = buildingType == BuildingType.Office
            ? Path.Combine(path, "morning")
            : path;
        int existingFiles = Directory.Exists(filesPath)
            ? Directory.EnumerateFiles(filesPath, "*.elvx", SearchOption.TopDirectoryOnly).Count()
            : 0;
        return existingFiles > 0 ? existingFiles : GetDefaultCopies(buildingType);
    }

    private static ElevateWorkflowStepResult ValidateExistingBatch(
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        int copiesCount)
    {
        IEnumerable<string> requiredFolders = buildingType == BuildingType.Office
            ? includeLunchPeak
                ? [Path.Combine(path, "morning"), Path.Combine(path, "lunch")]
                : [Path.Combine(path, "morning")]
            : [path];

        foreach (string requiredFolder in requiredFolders)
        {
            if (!Directory.Exists(requiredFolder))
            {
                return ElevateWorkflowStepResult.Failed(
                    $"Existing batch files were not found in '{requiredFolder}'.");
            }

            int existingCopies = Directory
                .EnumerateFiles(requiredFolder, "*.elvx", SearchOption.TopDirectoryOnly)
                .Count();
            if (existingCopies != copiesCount)
            {
                return ElevateWorkflowStepResult.Failed(
                    $"Existing batch in '{requiredFolder}' contains {existingCopies} .elvx files; expected {copiesCount}.");
            }
        }

        return ElevateWorkflowStepResult.Completed();
    }

    public void ModifyHandlingCapacity(string xmlFilePath, int newCapacity)
    {
        XDocument xmlDocument = LoadXml(xmlFilePath);
        SetHandlingCapacity(xmlDocument, newCapacity);
        SaveXml(xmlDocument, xmlFilePath);
    }

    private static void SetHandlingCapacity(XDocument xmlDocument, int newCapacity)
    {
        XElement? handlingCapacity = xmlDocument
            .Descendants("PassengerData")
            .Elements("Standard")
            .Elements("HandlingCapacity")
            .FirstOrDefault();
        if (handlingCapacity is not null)
        {
            handlingCapacity.Value = newCapacity.ToString(CultureInfo.InvariantCulture);
        }

        IEnumerable<XElement> periods = xmlDocument
            .Descendants("PassengerData")
            .Elements("Traffic")
            .Elements("Period")
            .Where(period => string.Equals((string?)period.Attribute("Id"), "0", StringComparison.Ordinal));

        foreach (XElement period in periods)
        {
            period.SetAttributeValue("TotalArrivalRate", newCapacity.ToString(CultureInfo.InvariantCulture));
        }
    }

    public void ModifyBuildingTypeOffice(string xmlFilePath, string peak)
    {
        XDocument xmlDocument = LoadXml(xmlFilePath);

        IEnumerable<XElement> periods = xmlDocument
            .Descendants("PassengerData")
            .Elements("Traffic")
            .Elements("Period")
            .Where(period => string.Equals((string?)period.Attribute("Id"), "0", StringComparison.Ordinal));

        foreach (XElement period in periods)
        {
            if (string.Equals(peak, "Morning", StringComparison.Ordinal))
            {
                period.SetAttributeValue("SplitUp", "100");
                period.SetAttributeValue("SplitDown", "0");
                period.SetAttributeValue("SplitInterfloor", "0");
            }
            else if (string.Equals(peak, "Lunch", StringComparison.Ordinal))
            {
                period.SetAttributeValue("SplitUp", "45");
                period.SetAttributeValue("SplitDown", "45");
                period.SetAttributeValue("SplitInterfloor", "10");
            }
        }

        XElement? buildingData = xmlDocument.Descendants("BuildingData").FirstOrDefault();
        if (buildingData is not null)
        {
            buildingData.SetAttributeValue("BuildingType", "1");
        }

        SaveXml(xmlDocument, xmlFilePath);
    }

    public void ModifyBuildingTypeResidence(string xmlFilePath, BuildingType buildingType)
    {
        XDocument xmlDocument = LoadXml(xmlFilePath);

        IEnumerable<XElement> periods = xmlDocument
            .Descendants("PassengerData")
            .Elements("Traffic")
            .Elements("Period")
            .Where(period => string.Equals((string?)period.Attribute("Id"), "0", StringComparison.Ordinal));

        foreach (XElement period in periods)
        {
            period.SetAttributeValue("SplitUp", "50");
            period.SetAttributeValue("SplitDown", "50");
            period.SetAttributeValue("SplitInterfloor", "0");
        }

        XElement? buildingData = xmlDocument.Descendants("BuildingData").FirstOrDefault();
        if (buildingData is not null)
        {
            string? value = buildingType switch
            {
                BuildingType.Residence => "3",
                BuildingType.Hotel => "2",
                _ => null,
            };

            if (value is not null)
            {
                buildingData.SetAttributeValue("BuildingType", value);
            }
        }

        SaveXml(xmlDocument, xmlFilePath);
    }

    public void ModifyTitle(string xmlFilePath, string peak)
    {
        XDocument xmlDocument = LoadXml(xmlFilePath);

        XElement? jobData = xmlDocument.Descendants("JobData").FirstOrDefault();
        if (jobData is not null)
        {
            string currentTitle = (string?)jobData.Attribute("JobTitle") ?? string.Empty;
            string suffix = string.Equals(peak, "Lunch", StringComparison.Ordinal)
                ? " (\u043E\u0431\u0435\u0434\u0435\u043D\u043D\u044B\u0439 \u043F\u0438\u043A)"
                : " (\u0443\u0442\u0440\u0435\u043D\u043D\u0438\u0439 \u043F\u0438\u043A)";
            jobData.SetAttributeValue("JobTitle", currentTitle + suffix);
        }

        SaveXml(xmlDocument, xmlFilePath);
    }

    public void GetArea(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException(path);
        }

        List<string> files = GetElvxFiles(path);
        string xmlFilePath = Path.Combine(path, ResolveBaseFileName(path, files));
        string csvFilePath = Path.Combine(path, "floor_area.csv");

        XDocument xmlDocument = LoadXml(xmlFilePath);

        IEnumerable<XElement> cars = xmlDocument
            .Descendants("ElevatorData")
            .Elements("Advanced")
            .Elements("Configuration")
            .Elements("Car");

        List<(string CarId, string FloorArea)> rows = new();
        foreach (XElement car in cars)
        {
            string carId = (string?)car.Attribute("Id") ?? string.Empty;
            string floorArea = (string?)car.Attribute("FloorAreaM2") ?? string.Empty;
            rows.Add((carId, floorArea));
        }

        if (rows.Count == 0)
        {
            return;
        }

        using StreamWriter writer = new(csvFilePath, false, Encoding.UTF8);
        writer.WriteLine("CarId;FloorAreaM2");
        foreach ((string carId, string floorArea) in rows)
        {
            writer.WriteLine($"{EscapeCsvValue(carId)};{EscapeCsvValue(floorArea)}");
        }
    }

    private static IEnumerable<ElevateRunManifestArtifact> CollectRunArtifacts(
        string path,
        BuildingType buildingType,
        bool includeLunchPeak)
    {
        if (buildingType == BuildingType.Office)
        {
            string morningPath = Path.Combine(path, "morning");
            if (Directory.Exists(morningPath))
            {
                foreach (ElevateRunManifestArtifact artifact in CollectScenarioArtifacts(morningPath, "morning"))
                {
                    yield return artifact;
                }
            }

            string lunchPath = Path.Combine(path, "lunch");
            if (includeLunchPeak && Directory.Exists(lunchPath))
            {
                foreach (ElevateRunManifestArtifact artifact in CollectScenarioArtifacts(lunchPath, "lunch"))
                {
                    yield return artifact;
                }
            }

            yield break;
        }

        foreach (ElevateRunManifestArtifact artifact in CollectScenarioArtifacts(path, null))
        {
            yield return artifact;
        }
    }

    private static IEnumerable<ElevateRunManifestArtifact> CollectScenarioArtifacts(string path, string? scenario)
    {
        foreach (string filePath in Directory.EnumerateFiles(path).OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
        {
            string? kind = TryGetRunArtifactKind(filePath);
            if (kind is null)
            {
                continue;
            }

            yield return new ElevateRunManifestArtifact
            {
                Kind = kind,
                Path = Path.GetFullPath(filePath),
                Scenario = scenario,
            };
        }
    }

    private static string? TryGetRunArtifactKind(string filePath)
    {
        string fileName = Path.GetFileName(filePath);
        string extension = Path.GetExtension(filePath);

        if (fileName.Equals("floor_area.csv", StringComparison.OrdinalIgnoreCase))
        {
            return ElevateRunManifestArtifactKinds.FloorArea;
        }

        if (fileName.Equals("batch_results.csv", StringComparison.OrdinalIgnoreCase))
        {
            return ElevateRunManifestArtifactKinds.BatchResults;
        }

        if (extension.Equals(".elvx", StringComparison.OrdinalIgnoreCase))
        {
            return ElevateRunManifestArtifactKinds.ElevateProject;
        }

        if (extension.Equals(".elvr", StringComparison.OrdinalIgnoreCase))
        {
            return ElevateRunManifestArtifactKinds.ElevateResult;
        }

        if (fileName.EndsWith("_elvx.csv", StringComparison.OrdinalIgnoreCase))
        {
            return ElevateRunManifestArtifactKinds.CsvOutput;
        }

        return null;
    }

    private IReadOnlyList<ElevateWorkflowStep> BuildWorkflowSteps(
        int copiesCount,
        string path,
        BuildingType buildingType,
        bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        bool forceRebuild)
    {
        return
        [
            new ElevateWorkflowStep(
                ElevateRunManifestStepNames.ValidateInputs,
                "validate_inputs()",
                _ => Task.FromResult(ValidateRunInputs(copiesCount))),
            new ElevateWorkflowStep(
                ElevateRunManifestStepNames.PrepareAndRunElevate,
                "makecopiesandrun()",
                async cancellationToken =>
                {
                    await MakeCopiesAndRunAsync(
                        buildingType,
                        path,
                        copiesCount,
                        includeLunchPeak,
                        morningProgress,
                        lunchProgress,
                        cancellationToken,
                        forceRebuild);
                    return ElevateWorkflowStepResult.Completed();
                }),
            new ElevateWorkflowStep(
                ElevateRunManifestStepNames.CollectArtifacts,
                "get_area()",
                _ =>
                {
                    CollectAreas(path, buildingType, includeLunchPeak);
                    IReadOnlyList<ElevateRunManifestArtifact> artifacts =
                        CollectRunArtifacts(path, buildingType, includeLunchPeak).ToList();
                    return Task.FromResult(ElevateWorkflowStepResult.Completed(artifacts));
                }),
        ];
    }

    private static ElevateWorkflowStepResult ValidateRunInputs(int copiesCount)
    {
        return copiesCount < 1
            ? ElevateWorkflowStepResult.Failed("Copy count must be >= 1.")
            : ElevateWorkflowStepResult.Completed();
    }

    private void CollectAreas(string path, BuildingType buildingType, bool includeLunchPeak)
    {
        if (buildingType == BuildingType.Office)
        {
            if (includeLunchPeak)
            {
                GetArea(Path.Combine(path, "lunch"));
            }

            GetArea(Path.Combine(path, "morning"));
            return;
        }

        GetArea(path);
    }

    private async Task MakeCopiesAndRunAsync(
        BuildingType buildingType,
        string path,
        int copiesCount,
        bool includeLunchPeak,
        IProgress<ElevateProgressInfo>? morningProgress,
        IProgress<ElevateProgressInfo>? lunchProgress,
        CancellationToken cancellationToken,
        bool forceRebuild)
    {
        HashSet<string> trackedGeneratedCopies = GetTrackedGeneratedCopyFileNames(path);
        List<string> files = GetElvxFiles(path)
            .Where(fileName => !trackedGeneratedCopies.Contains(fileName))
            .ToList();
        string baseFileName = ResolveBaseFileName(path, files);

        if (buildingType is BuildingType.Residence or BuildingType.Hotel)
        {
            string residenceBaseFilePath = Path.Combine(path, baseFileName);
            cancellationToken.ThrowIfCancellationRequested();
            _ = LoadXml(residenceBaseFilePath);

            List<string> plannedCopyFileNames = BuildScenarioProjectFileNames(baseFileName, copiesCount)
                .Skip(1)
                .ToList();
            foreach (string plannedCopyFileName in plannedCopyFileNames)
            {
                string plannedCopyPath = Path.Combine(path, plannedCopyFileName);
                if (!trackedGeneratedCopies.Contains(plannedCopyFileName))
                {
                    EnsureCopyTargetDoesNotExist(plannedCopyPath);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            ModifyBuildingTypeResidence(residenceBaseFilePath, buildingType);
            DeleteTrackedGeneratedCopies(path, trackedGeneratedCopies);
            ClearGeneratedOutputs(path, trackedGeneratedCopies.Append(baseFileName).Concat(plannedCopyFileNames));
            List<string> generatedCopies = new();

            for (int copyOffset = 0; copyOffset < plannedCopyFileNames.Count; copyOffset++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int copyIndex = copyOffset + 2;
                string newFileName = plannedCopyFileNames[copyOffset];
                string newFilePath = Path.Combine(path, newFileName);
                generatedCopies.Add(newFileName);
                SaveTrackedGeneratedCopies(path, generatedCopies);
                File.Copy(
                    residenceBaseFilePath,
                    newFilePath,
                    overwrite: false);
                ModifyHandlingCapacity(newFilePath, copyIndex);
            }

            await launcherService.LaunchResidenceAsync(path, morningProgress, cancellationToken);
            return;
        }

        if (buildingType != BuildingType.Office)
        {
            throw new InvalidOperationException($"Unknown building type: {buildingType}");
        }

        string officeBaseFilePath = Path.Combine(path, baseFileName);
        cancellationToken.ThrowIfCancellationRequested();
        _ = LoadXml(officeBaseFilePath);
        DeleteTrackedGeneratedCopies(path, trackedGeneratedCopies);

        string morningPath = Path.Combine(path, "morning");
        PrepareOfficeScenarioIfNeeded(
            officeBaseFilePath,
            morningPath,
            baseFileName,
            "Morning",
            copiesCount,
            cancellationToken,
            forceRebuild);

        if (includeLunchPeak)
        {
            string lunchPath = Path.Combine(path, "lunch");
            PrepareOfficeScenarioIfNeeded(
                officeBaseFilePath,
                lunchPath,
                baseFileName,
                "Lunch",
                copiesCount,
                cancellationToken,
                forceRebuild);
        }

        await launcherService.LaunchOfficeAsync(
            path,
            includeLunchPeak,
            morningProgress,
            lunchProgress,
            cancellationToken);
    }

    private void PrepareOfficeScenarioIfNeeded(
        string sourceBaseFilePath,
        string scenarioPath,
        string baseFileName,
        string peak,
        int copiesCount,
        CancellationToken cancellationToken,
        bool forceRebuild)
    {
        ElevateScenarioFingerprint fingerprint = scenarioStateService.CreateFingerprint(
            sourceBaseFilePath,
            baseFileName,
            peak,
            copiesCount);
        bool outputsComplete = ElevateLauncherService.HasCompletedScenarioOutputs(
            scenarioPath,
            copiesCount);
        if (!forceRebuild && scenarioStateService.IsCurrent(scenarioPath, fingerprint) && outputsComplete)
        {
            return;
        }

        List<string> managedFiles = BuildScenarioProjectFileNames(baseFileName, copiesCount);
        if (!forceRebuild && !scenarioStateService.HasManifest(scenarioPath) &&
            outputsComplete &&
            CanAdoptLegacyScenario(
                sourceBaseFilePath,
                scenarioPath,
                managedFiles))
        {
            scenarioStateService.Save(scenarioPath, fingerprint, managedFiles);
            return;
        }

        ResetScenarioArtifacts(scenarioPath, managedFiles);
        string scenarioBaseFilePath = Path.Combine(scenarioPath, baseFileName);
        File.Copy(sourceBaseFilePath, scenarioBaseFilePath, overwrite: true);
        ModifyBuildingTypeOffice(scenarioBaseFilePath, peak);
        ModifyTitle(scenarioBaseFilePath, peak);

        for (int i = 2; i <= copiesCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string newFileName = managedFiles[i - 1];
            string copyPath = Path.Combine(scenarioPath, newFileName);

            File.Copy(
                scenarioBaseFilePath,
                copyPath,
                overwrite: false);
            ModifyHandlingCapacity(copyPath, i);
        }

        scenarioStateService.Save(scenarioPath, fingerprint, managedFiles);
    }

    private static List<string> BuildScenarioProjectFileNames(
        string baseFileName,
        int copiesCount)
    {
        List<string> fileNames = [baseFileName];
        for (int index = 2; index <= copiesCount; index++)
        {
            fileNames.Add(BuildCopyFileName(baseFileName, index));
        }

        return fileNames;
    }

    private static bool CanAdoptLegacyScenario(
        string sourceBaseFilePath,
        string scenarioPath,
        IReadOnlyList<string> managedFiles)
    {
        DateTime sourceWriteTimeUtc = File.GetLastWriteTimeUtc(sourceBaseFilePath);
        foreach (string fileName in managedFiles)
        {
            string projectPath = Path.Combine(scenarioPath, fileName);
            if (!File.Exists(projectPath) ||
                File.GetLastWriteTimeUtc(projectPath) < sourceWriteTimeUtc)
            {
                return false;
            }

            if (PartialBatchResume.FindResultCsv(projectPath, sourceWriteTimeUtc) is null)
            {
                return false;
            }
        }

        return IsNonEmptyFileAtLeastAsNewAs(
            Path.Combine(scenarioPath, "batch_results.csv"),
            sourceWriteTimeUtc);
    }

    private static bool IsNonEmptyFileAtLeastAsNewAs(
        string path,
        DateTime minimumWriteTimeUtc)
    {
        return File.Exists(path) &&
               new FileInfo(path).Length > 0 &&
               File.GetLastWriteTimeUtc(path) >= minimumWriteTimeUtc;
    }

    private static string BuildCopyFileName(string sourceFileName, int copyIndex)
    {
        FileNamingScheme scheme = GetFileNamingScheme(sourceFileName);
        if (string.IsNullOrWhiteSpace(scheme.Prefix))
        {
            throw new InvalidOperationException($"Cannot build copy name from '{sourceFileName}'.");
        }

        string suffix = scheme.DigitWidth > 0
            ? copyIndex.ToString($"D{scheme.DigitWidth}", CultureInfo.InvariantCulture)
            : copyIndex.ToString(CultureInfo.InvariantCulture);
        return $"{scheme.Prefix}{suffix}.elvx";
    }

    private static List<string> GetElvxFiles(string path)
    {
        return Directory
            .EnumerateFiles(path, "*.elvx")
            .Select(Path.GetFileName)
            .Where(fileName => !string.IsNullOrWhiteSpace(fileName))
            .Cast<string>()
            .OrderBy(fileName => fileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ResolveBaseFileName(string path, IReadOnlyList<string> files)
    {
        if (files.Count == 0)
        {
            throw new FileNotFoundException($"No .elvx files found in '{path}'.");
        }

        string? indexOneFile = GetUniqueCandidate(files, fileName => GetFileNamingScheme(fileName).SeedIndex == 1);
        if (!string.IsNullOrWhiteSpace(indexOneFile))
        {
            return indexOneFile;
        }

        string? noDigitFile = GetUniqueCandidate(files, fileName => GetFileNamingScheme(fileName).SeedIndex is null);
        if (!string.IsNullOrWhiteSpace(noDigitFile))
        {
            return noDigitFile;
        }

        if (files.Count == 1)
        {
            return files[0];
        }

        throw new InvalidOperationException(
            $"Cannot determine the base .elvx file in '{path}'. Keep only the seed file in the root folder or use a file with index 1.");
    }

    private static string? GetUniqueCandidate(
        IReadOnlyList<string> files,
        Func<string, bool> predicate)
    {
        List<string> matches = files.Where(predicate).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private void ResetScenarioArtifacts(
        string path,
        IReadOnlyCollection<string> expectedManagedFiles)
    {
        Directory.CreateDirectory(path);
        HashSet<string> managedFileNames = scenarioStateService
            .GetManagedFiles(path)
            .Select(Path.GetFileName)
            .Where(fileName => !string.IsNullOrWhiteSpace(fileName))
            .Cast<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        managedFileNames.UnionWith(expectedManagedFiles);

        HashSet<string> managedOutputNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "batch_results.csv",
            "floor_area.csv",
        };
        foreach (string managedFileName in managedFileNames)
        {
            string fileStem = Path.GetFileNameWithoutExtension(managedFileName);
            managedOutputNames.Add($"{fileStem}_elvx.csv");
            managedOutputNames.Add($"{fileStem}.elvr");
        }

        foreach (string file in Directory.EnumerateFiles(path))
        {
            string fileName = Path.GetFileName(file);
            if (managedFileNames.Contains(fileName) ||
                managedOutputNames.Contains(fileName))
            {
                File.Delete(file);
            }
        }

        scenarioStateService.DeleteManifest(path);
    }

    private static HashSet<string> GetTrackedGeneratedCopyFileNames(string path)
    {
        HashSet<string> fileNames = new(StringComparer.OrdinalIgnoreCase);
        string manifestPath = GetGeneratedCopiesManifestPath(path);
        if (!File.Exists(manifestPath))
        {
            return fileNames;
        }

        foreach (string fileName in File.ReadLines(manifestPath))
        {
            if (!TryResolveTrackedGeneratedCopyPath(path, fileName, out string candidatePath))
            {
                continue;
            }

            fileNames.Add(Path.GetFileName(candidatePath));
        }

        return fileNames;
    }

    private static void DeleteTrackedGeneratedCopies(
        string path,
        IReadOnlyCollection<string> trackedFileNames)
    {
        foreach (string fileName in trackedFileNames)
        {
            string candidatePath = Path.Combine(path, fileName);
            if (File.Exists(candidatePath))
            {
                File.Delete(candidatePath);
            }
        }

        string manifestPath = GetGeneratedCopiesManifestPath(path);
        File.Delete(manifestPath);
    }

    private static void ClearGeneratedOutputs(string path, IEnumerable<string> projectNames)
    {
        HashSet<string> outputs = new(StringComparer.OrdinalIgnoreCase) { "batch_results.csv", "floor_area.csv" };
        foreach (string name in projectNames)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            outputs.Add($"{stem}_elvx.csv");
            outputs.Add($"{stem}.elvr");
        }

        foreach (string file in Directory.EnumerateFiles(path))
        {
            if (outputs.Contains(Path.GetFileName(file))) File.Delete(file);
        }
    }

    private static void SaveTrackedGeneratedCopies(string path, IEnumerable<string> fileNames)
    {
        string manifestPath = GetGeneratedCopiesManifestPath(path);
        List<string> entries = fileNames
            .Select(fileName => fileName?.Trim() ?? string.Empty)
            .Where(fileName => TryResolveTrackedGeneratedCopyPath(path, fileName, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(fileName => fileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (entries.Count == 0)
        {
            if (File.Exists(manifestPath))
            {
                File.Delete(manifestPath);
            }

            return;
        }

        string temporaryManifestPath = $"{manifestPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllLines(temporaryManifestPath, entries);
            File.Move(temporaryManifestPath, manifestPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryManifestPath))
                {
                    File.Delete(temporaryManifestPath);
                }
            }
            catch
            {
                // Preserve the original manifest write error; stale temp files are harmless.
            }
        }
    }

    internal static bool TryResolveTrackedGeneratedCopyPath(
        string projectPath,
        string? manifestEntry,
        out string candidatePath)
    {
        candidatePath = string.Empty;
        string fileName = manifestEntry?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName is "." or ".." ||
            Path.IsPathRooted(fileName) ||
            fileName.Contains('/') ||
            fileName.Contains('\\') ||
            fileName.Contains(':') ||
            !Path.GetExtension(fileName).Equals(".elvx", StringComparison.OrdinalIgnoreCase) ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        string normalizedProjectPath = Path.GetFullPath(projectPath);
        string resolvedPath = Path.GetFullPath(Path.Combine(normalizedProjectPath, fileName));
        string relativePath = Path.GetRelativePath(normalizedProjectPath, resolvedPath);
        if (Path.IsPathRooted(relativePath) ||
            relativePath.StartsWith("..", StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(relativePath), relativePath, StringComparison.Ordinal))
        {
            return false;
        }

        candidatePath = resolvedPath;
        return true;
    }

    private static string GetGeneratedCopiesManifestPath(string path)
    {
        return Path.Combine(path, GeneratedCopiesManifestFileName);
    }

    private static FileNamingScheme GetFileNamingScheme(string sourceFileName)
    {
        string baseName = Path.GetFileNameWithoutExtension(sourceFileName) ?? string.Empty;
        int endIndex = baseName.Length;
        while (endIndex > 0 && char.IsDigit(baseName[endIndex - 1]))
        {
            endIndex--;
        }

        string prefix = baseName[..endIndex];
        string digits = baseName[endIndex..];
        int? seedIndex = digits.Length > 0 &&
                         int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedSeedIndex)
            ? parsedSeedIndex
            : null;

        return new FileNamingScheme(prefix, digits.Length, seedIndex);
    }

    private static void EnsureCopyTargetDoesNotExist(string filePath)
    {
        if (File.Exists(filePath))
        {
            throw new InvalidOperationException(
                $"Cannot overwrite existing .elvx file: {filePath}. Remove the conflicting file or clean the folder first.");
        }
    }

    private static XDocument LoadXml(string xmlFilePath)
    {
        if (!File.Exists(xmlFilePath))
        {
            throw new FileNotFoundException($"XML file not found: {xmlFilePath}", xmlFilePath);
        }

        return XDocument.Load(xmlFilePath);
    }

    private void SaveXml(XDocument xmlDocument, string xmlFilePath)
    {
        SaveXmlAtomically(xmlDocument, xmlFilePath, writeTemporaryXmlFile);
    }

    internal static void SaveXmlAtomically(
        XDocument xmlDocument,
        string xmlFilePath,
        Action<XDocument, string>? writeTemporaryFile = null)
    {
        string outputDirectory = Path.GetDirectoryName(xmlFilePath) ?? string.Empty;
        string temporaryPath = Path.Combine(
            outputDirectory,
            $".{Path.GetFileName(xmlFilePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            if (writeTemporaryFile is null)
            {
                xmlDocument.Save(temporaryPath, SaveOptions.None);
            }
            else
            {
                writeTemporaryFile(xmlDocument, temporaryPath);
            }

            if (File.Exists(xmlFilePath))
            {
                File.Replace(temporaryPath, xmlFilePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, xmlFilePath);
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                    // Preserve the original save/replace failure; cleanup is best effort.
                }
                catch (UnauthorizedAccessException)
                {
                    // Preserve the original save/replace failure; cleanup is best effort.
                }
            }
        }
    }

    private static string EscapeCsvValue(string value)
    {
        if (value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return value;
    }

    private sealed record FileNamingScheme(string Prefix, int DigitWidth, int? SeedIndex);
}
