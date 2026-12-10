using ElevateHelperWinUI.Models.Reports;
using ElevateHelperWinUI.Services;
using ElevateHelperWinUI.Services.Reports;
using PdfSharp.Pdf.IO;

namespace ElevateHelper.Tests;

public sealed class ReportPdfRendererTests
{
    [Fact]
    public void InterpolateMetricPoints_AddsExactHalfStepMidpoints()
    {
        ReportMetricPointModel[] simulation =
        [
            new(1, 10, 20, 1, 2, false),
            new(2, 14, 28, 3, 6, false),
        ];

        IReadOnlyList<ReportMetricPointModel> points = ElevateReportService.InterpolateMetricPoints(simulation);

        Assert.Equal(3, points.Count);
        Assert.Equal(1.5, points[1].Hc5);
        Assert.Equal(12, points[1].Wt);
        Assert.Equal(24, points[1].Ttd);
        Assert.Equal(2, points[1].IntermediateStops);
        Assert.Equal(4, points[1].LongWaitPercent);
        Assert.True(points[1].IsInterpolated);
    }

    [Fact]
    public void BuildCappedTimeSeries_StopsAtFirstSimulationAboveMaximum()
    {
        ReportMetricPointModel[] simulation =
        [
            new(1, 35, 110, 1, 2, false),
            new(2, 200, 185, 3, 6, false),
            new(3, 40, 90, 4, 8, false),
        ];
        IReadOnlyList<ReportMetricPointModel> points = ElevateReportService.InterpolateMetricPoints(simulation);

        CappedMetricSeries wt = ReportPdfRenderer.BuildCappedTimeSeries(points, point => point.Wt, 150);
        CappedMetricSeries ttd = ReportPdfRenderer.BuildCappedTimeSeries(points, point => point.Ttd, 150);

        Assert.Equal(2, wt.BoundaryIndex);
        Assert.Equal(2, wt.BoundaryHc5);
        Assert.Null(wt.SyntheticBridge);
        Assert.Equal(new double?[] { 35, 92.5, null, null, null }, wt.Values);
        Assert.Equal(2, ttd.BoundaryIndex);
        Assert.Equal(2, ttd.BoundaryHc5);
        Assert.Null(ttd.SyntheticBridge);
        Assert.Equal(new double?[] { 110, 130, null, null, null }, ttd.Values);
    }

    [Fact]
    public void BuildCappedTimeSeries_KeepsValuesAtOrBelowMaximum()
    {
        ReportMetricPointModel[] simulation =
        [
            new(1, 150, 120, 1, 2, false),
            new(2, 140, 130, 3, 6, false),
        ];
        IReadOnlyList<ReportMetricPointModel> points = ElevateReportService.InterpolateMetricPoints(simulation);

        CappedMetricSeries series = ReportPdfRenderer.BuildCappedTimeSeries(points, point => point.Wt, 150);

        Assert.Null(series.BoundaryIndex);
        Assert.Null(series.BoundaryHc5);
        Assert.Null(series.SyntheticBridge);
        Assert.Equal(new double?[] { 150, 145, 140 }, series.Values);
    }

    [Fact]
    public void BuildCappedTimeSeries_EarlyStopAddsHalfStepAndDashedBoundary()
    {
        ReportMetricPointModel[] simulation =
        [
            new(5, 30, 70, 1, 2, false),
            new(6, 40, 90, 2, 4, false),
        ];
        IReadOnlyList<ReportMetricPointModel> points = ElevateReportService.InterpolateMetricPoints(simulation);

        CappedMetricSeries wt = ReportPdfRenderer.BuildCappedTimeSeries(points, point => point.Wt, 150, 13);
        CappedMetricSeries ttd = ReportPdfRenderer.BuildCappedTimeSeries(points, point => point.Ttd, 150, 13);

        Assert.Null(wt.BoundaryIndex);
        Assert.Equal(7, wt.BoundaryHc5);
        Assert.Equal(new CappedMetricBridge(6.5, 95), wt.SyntheticBridge);
        Assert.Equal(new double?[] { 30, 35, 40 }, wt.Values);
        Assert.Null(ttd.BoundaryIndex);
        Assert.Equal(7, ttd.BoundaryHc5);
        Assert.Equal(new CappedMetricBridge(6.5, 120), ttd.SyntheticBridge);
        Assert.Equal(new double?[] { 70, 80, 90 }, ttd.Values);
    }

    [Fact]
    public void CalculateBuildingPopulationTotals_ExcludesParkingFromBothTotals()
    {
        ReportBuildingFloorModel[] floors =
        [
            new("1", 4.2, 0, "Лобби", 0, 0, 0),
            new("2", 4.2, 4.2, "Офис", 100, 0.8, 80),
            new("3", 4.2, 8.4, "Офис", 100, 0.8, 80),
            new("P1", 4.2, -4.2, "Парковка", 50, 1.2, 60),
            new("P2", 4.2, -8.4, "Паркинг", 40, 1.2, 48),
            new("B2", 3.2, -11.6, "Кладовая", 25, 1.2, 30),
        ];

        (double population, double calculatedPopulation) =
            ReportPdfRenderer.CalculateBuildingPopulationTotals(floors);

        Assert.Equal(225, population);
        Assert.Equal(190, calculatedPopulation);
    }

    [Theory]
    [InlineData(4, "4,000")]
    [InlineData(4.2, "4,200")]
    [InlineData(0, "0,000")]
    [InlineData(double.NaN, "—")]
    public void FormatFloorHeight_UsesThreeFixedDecimals(double value, string expected)
    {
        Assert.Equal(expected, ReportPdfRenderer.FormatFloorHeight(value));
    }

    [Theory]
    [InlineData(4.2, "+4,200")]
    [InlineData(-4.2, "-4,200")]
    [InlineData(0, "±0,000")]
    [InlineData(0.0004, "±0,000")]
    [InlineData(-0.0004, "±0,000")]
    [InlineData(0.0005, "+0,001")]
    [InlineData(-0.0005, "-0,001")]
    [InlineData(double.PositiveInfinity, "—")]
    public void FormatFloorElevation_SignsRoundedThreeDecimalValue(double value, string expected)
    {
        Assert.Equal(expected, ReportPdfRenderer.FormatFloorElevation(value));
    }

    [Theory]
    [InlineData(13, "при HC5 13%")]
    [InlineData(6.5, "при HC5 6,5%")]
    public void FormatMetricHc5Caption_MakesSelectedCapacityExplicit(double hc5, string expected)
    {
        Assert.Equal(expected, ReportPdfRenderer.FormatMetricHc5Caption(hc5));
    }

    [Theory]
    [InlineData(13, 25, 13)]
    [InlineData(8, 15, 8)]
    public void BuildHc5AxisValues_AlwaysCoversBuildingTypeMaximum(int maximum, int expectedCount, double expectedLast)
    {
        IReadOnlyList<double> values = ReportPdfRenderer.BuildHc5AxisValues(maximum);

        Assert.Equal(expectedCount, values.Count);
        Assert.Equal(1, values[0]);
        Assert.Equal(expectedLast, values[^1]);
    }

    [Fact]
    public void Hc5PositionRatio_DoesNotStretchEarlyStoppedSeriesToChartEnd()
    {
        Assert.Equal(0, ReportPdfRenderer.Hc5PositionRatio(1, 13));
        Assert.Equal(5d / 12d, ReportPdfRenderer.Hc5PositionRatio(6, 13), 10);
        Assert.Equal(1, ReportPdfRenderer.Hc5PositionRatio(13, 13));
        Assert.Equal(1, ReportPdfRenderer.Hc5PositionRatio(8, 8));
    }

    [Fact]
    public void LiftConfigurationSummary_AccountsForEveryLift()
    {
        ReportDocumentModel model = CreateModel(floorCount: 14, elevatorCount: 7);

        Assert.Equal(2, ReportLiftConfiguration.CountDistinct(model.LiftGroup.Lifts));
        Assert.Equal("7 лифтов · 2 конфигурации", ElevateReportService.BuildCompactElevatorSummary(model.LiftGroup.Lifts));
        Assert.Equal("1600 / 2000 кг",
            ReportPdfRenderer.SummarizeLiftValues(model.LiftGroup.Lifts, lift => lift.CapacityKg, "кг"));
    }

    [Fact]
    public void LiftConfigurationAndSummary_IncludeCabinType()
    {
        ReportDocumentModel model = CreateModel(floorCount: 2, elevatorCount: 2);
        ReportLiftModel[] lifts = model.LiftGroup.Lifts.ToArray();
        lifts[0] = lifts[0] with { CabinType = "Double Deck" };

        Assert.Equal(2, ReportLiftConfiguration.CountDistinct(lifts));
        Assert.Equal("2 лифта · 2 конфигурации · Double Deck: 1",
            ElevateReportService.BuildCompactElevatorSummary(lifts));
    }

    [Fact]
    public void DoubleDeckCapacity_IsFormattedForReportDisplaysWithoutChangingRawCapacity()
    {
        ReportLiftModel[] lifts = CreateModel(floorCount: 2, elevatorCount: 2).LiftGroup.Lifts
            .Select(lift => lift with { CapacityKg = "1800", CabinType = "dOuBlE dEcK" })
            .ToArray();
        lifts[1] = lifts[0] with { Number = 2 };

        Assert.All(lifts, lift =>
        {
            Assert.Equal("1800", lift.CapacityKg);
            Assert.Equal("1800×2", lift.DisplayCapacityKg);
        });
        Assert.Equal("1800×2 кг",
            ReportPdfRenderer.SummarizeLiftValues(lifts, lift => lift.DisplayCapacityKg, "кг"));
        Assert.Equal("2 шт × 1800×2 кг · 2,5 м/с · Double Deck (двухэтажная)",
            ElevateReportService.BuildCompactElevatorSummary(lifts));
    }

    [Fact]
    public void MixedDeckGroupCapacity_SummaryShowsEachDisplayedCapacity()
    {
        ReportLiftModel[] lifts = CreateModel(floorCount: 2, elevatorCount: 2).LiftGroup.Lifts.ToArray();
        lifts[0] = lifts[0] with { CapacityKg = "1800", CabinType = "Double Deck" };
        lifts[1] = lifts[1] with { CapacityKg = "1800", CabinType = "Single Deck" };

        Assert.Equal("1800×2 / 1800 кг",
            ReportPdfRenderer.SummarizeLiftValues(lifts, lift => lift.DisplayCapacityKg, "кг"));
    }

    [Theory]
    [InlineData("1800", "Double Deck", "1800×2")]
    [InlineData("1800", "double deck destination control", "1800")]
    [InlineData("—", "Double Deck", "—")]
    [InlineData("", "Double Deck", "")]
    public void FormatDisplayCapacity_OnlyAddsMultiplierForKnownDoubleDeck(
        string capacity, string cabinType, string expected)
    {
        Assert.Equal(expected, ReportLiftModel.FormatDisplayCapacity(capacity, cabinType));
    }

    [Fact]
    public void FitLogoDestination_PreservesVisibleLogoAspectRatio()
    {
        var destination = ReportPdfRenderer.FitLogoDestination(32, 28, 106, 35);

        Assert.Equal(278.25 / 94.25, destination.Width / destination.Height, 10);
        Assert.True(destination.Width <= 106);
        Assert.True(destination.Height <= 35);
    }

    [Fact]
    public void Generate_FigmaSizedScenario_CreatesSixA4Pages()
    {
        ReportDocumentModel model = CreateModel(floorCount: 14, elevatorCount: 7);
        string pdfPath = Generate(model);

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(6, document.PageCount);
        Assert.All(document.Pages.Cast<PdfSharp.Pdf.PdfPage>(), page =>
        {
            Assert.InRange(page.Width.Point, 594.9, 595.1);
            Assert.InRange(page.Height.Point, 841.9, 842.1);
        });
    }

    [Fact]
    public void Generate_MinimalScenario_DoesNotAddEmptyContinuationPages()
    {
        ReportDocumentModel model = CreateModel(floorCount: 1, elevatorCount: 1);
        string pdfPath = Generate(model);

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(6, document.PageCount);
    }

    [Fact]
    public void Generate_LargeScenario_PaginatesTablesAndRepeatsPageChrome()
    {
        ReportDocumentModel model = CreateModel(floorCount: 80, elevatorCount: 9);
        string pdfPath = Generate(model);

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.True(document.PageCount >= 9);
        Assert.All(document.Pages.Cast<PdfSharp.Pdf.PdfPage>(), page =>
        {
            Assert.InRange(page.Width.Point, 594.9, 595.1);
            Assert.InRange(page.Height.Point, 841.9, 842.1);
        });
    }

    [Fact]
    public void Generate_RepeatedFloorsStillGetSeparateRowsAndContinuationPages()
    {
        ReportDocumentModel model = CreateModel(floorCount: 15, elevatorCount: 1);
        string pdfPath = Generate(model);

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(8, document.PageCount);
    }

    [Fact]
    public void Generate_TrafficRowsBeyondContinuationCapacity_AddsPage()
    {
        ReportDocumentModel model = CreateModel(floorCount: 68, elevatorCount: 1);
        string pdfPath = Generate(model);

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(13, document.PageCount);
    }

    [Fact]
    public void Generate_LongTextScenario_CompletesWithoutLayoutFailure()
    {
        string longName = string.Join(' ', Enumerable.Repeat("Многофункциональный административно-гостиничный комплекс", 8));
        ReportDocumentModel original = CreateModel(floorCount: 18, elevatorCount: 4);
        ReportDocumentModel model = original with
        {
            Metadata = original.Metadata with
            {
                ProjectName = longName,
                AddressOrCalculation = longName,
                Author = longName,
            },
        };
        string pdfPath = Generate(model);

        Assert.True(new FileInfo(pdfPath).Length > 20_000);
        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.True(document.PageCount >= 6);
    }

    [Fact]
    public void Generate_TimeSeriesAbove150_CreatesClippedAssessmentPreview()
    {
        ReportDocumentModel original = CreateModel(floorCount: 14, elevatorCount: 7);
        double[] wt = [12, 14, 16, 18, 20, 22, 24, 27, 30, 33, 35, 200, 220];
        double[] ttd = [48, 52, 57, 62, 68, 75, 83, 92, 101, 110, 185, 205, 225];
        List<ReportMetricPointModel> simulation = Enumerable.Range(1, 13)
            .Select(index => new ReportMetricPointModel(index, wt[index - 1], ttd[index - 1], index * 0.2, index * 0.1, false))
            .ToList();
        IReadOnlyList<ReportMetricPointModel> display = ElevateReportService.InterpolateMetricPoints(simulation);
        ReportDocumentModel model = original with
        {
            Assessment = original.Assessment with
            {
                SimulationPoints = simulation,
                DisplayPoints = display,
                TargetWt = 60,
                ActiveThreshold = original.Assessment.ActiveThreshold with { TtdSeconds = 120 },
            },
        };
        string pdfPath = Path.Combine(Path.GetTempPath(), $"elevate-report-capped-time-series-{TargetFrameworkSuffix()}.pdf");

        using (ReportPdfRenderer renderer = new(model, FindAssetRoot()))
        {
            renderer.Generate(pdfPath);
        }

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(6, document.PageCount);
        Assert.True(new FileInfo(pdfPath).Length > 20_000);
    }

    [Fact]
    public void Generate_EarlyStoppedOfficeSeries_KeepsFullHc5Scale()
    {
        ReportDocumentModel original = CreateModel(floorCount: 14, elevatorCount: 7);
        List<ReportMetricPointModel> simulation = original.Assessment.SimulationPoints.Take(6).ToList();
        IReadOnlyList<ReportMetricPointModel> display = ElevateReportService.InterpolateMetricPoints(simulation);
        ReportMetricPointModel selected = simulation[^1];
        ReportDocumentModel model = original with
        {
            Assessment = original.Assessment with
            {
                Hc5Maximum = 13,
                SimulationPoints = simulation,
                DisplayPoints = display,
                Result = new ReportAssessmentResultModel(
                    selected.Hc5,
                    selected.Wt,
                    selected.Ttd,
                    selected.IntermediateStops,
                    selected.LongWaitPercent,
                    original.Assessment.Rating),
            },
            Traffic = original.Traffic with
            {
                SimulationCount = simulation.Count,
                DisplayPointCount = display.Count,
            },
        };
        string pdfPath = Path.Combine(Path.GetTempPath(), $"elevate-report-early-stopped-{TargetFrameworkSuffix()}.pdf");

        using (ReportPdfRenderer renderer = new(model, FindAssetRoot()))
        {
            renderer.Generate(pdfPath);
        }

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(6, document.PageCount);
        Assert.True(new FileInfo(pdfPath).Length > 20_000);
    }

    [Fact]
    public void Generate_ParkingEntrances_UsesOnlyDestinationFloorsForDescendingPercentages()
    {
        ReportDocumentModel original = CreateModel(floorCount: 26, elevatorCount: 7);
        const double destinationShare = 155d / 3565d * 100d;
        List<ReportBuildingFloorModel> buildingFloors =
        [
            new("−2", 3.3, -6.6, "Паркинг", 149, 1.2, 178.8),
            new("−1", 3.3, -3.3, "Паркинг", 149, 1.2, 178.8),
            new("1", 4.2, 0, "Лобби", 0, 0, 0),
            .. Enumerable.Range(2, 23).Select(floor => new ReportBuildingFloorModel(
                floor.ToString(), 4.2, (floor - 1) * 4.2, "Офис", 155, 0.8, 124)),
        ];
        List<ReportTrafficFloorModel> trafficFloors =
        [
            new("−2", 1, "149", "1,2", "5% ↑", "—", "—", 5d),
            new("−1", 1, "149", "1,2", "5% ↑", "—", "—", 5d),
            new("1", 1, "0", "0", "90% ↑", "—", "—", 90d),
            .. Enumerable.Range(2, 23).Select(floor => new ReportTrafficFloorModel(
                floor.ToString(), 1, "155", "0,8", "4,3% ↓", "—", "—", destinationShare)),
        ];
        ReportDocumentModel model = original with
        {
            Building = original.Building with
            {
                TotalLevels = buildingFloors.Count,
                OccupiedLevels = 25,
                CalculatedPopulation = 3209.6,
                PresenceSummary = "0,8 / 1,2",
                Floors = buildingFloors,
            },
            Traffic = original.Traffic with { Floors = trafficFloors },
        };
        string pdfPath = Path.Combine(Path.GetTempPath(), $"elevate-report-parking-normalization-{TargetFrameworkSuffix()}.pdf");

        using (ReportPdfRenderer renderer = new(model, FindAssetRoot()))
        {
            renderer.Generate(pdfPath);
        }

        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        Assert.Equal(8, document.PageCount);
        Assert.True(new FileInfo(pdfPath).Length > 20_000);
    }

    private static string Generate(ReportDocumentModel model)
    {
        string output = Path.Combine(Path.GetTempPath(), $"elevate-report-{Guid.NewGuid():N}.pdf");
        using ReportPdfRenderer renderer = new(model, FindAssetRoot());
        renderer.Generate(output);
        return output;
    }

    private static string TargetFrameworkSuffix()
    {
        string frameworkName = AppContext.TargetFrameworkName ?? $"runtime-{Environment.Version.Major}";
        string framework = new string(frameworkName.Where(char.IsLetterOrDigit).ToArray());
        return $"{framework}-{Environment.ProcessId}";
    }

    internal static string FindAssetRoot()
    {
        string[] candidates =
        [
            Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Reports"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../Assets/Reports")),
        ];
        return candidates.First(path => File.Exists(Path.Combine(path, "Fonts", "Geologica-Regular.ttf")));
    }

    internal static ReportDocumentModel CreateModel(int floorCount, int elevatorCount)
    {
        int simulationCount = 13;
        List<ReportMetricPointModel> simulation = Enumerable.Range(1, simulationCount)
            .Select(index => new ReportMetricPointModel(index, 3 + index * 2.4, 24 + index * 3.1, index * 0.2, index * 0.1, false))
            .ToList();
        IReadOnlyList<ReportMetricPointModel> display = ElevateReportService.InterpolateMetricPoints(simulation);
        List<ReportLiftModel> lifts = Enumerable.Range(1, elevatorCount)
            .Select(index => index == elevatorCount && elevatorCount > 1
                ? new ReportLiftModel(index, "2000", 4.20, "3,0", "1,0", "1,2", "0,6", "1200", "ЦО",
                    "0,5", "2,0", "3,3", "2,2")
                : new ReportLiftModel(index, "1600", 3.36, "2,5", "0,9", "1,0", "0,5", "1100", "ЦО",
                    "0,5", "1,9", "3,1", "2,0"))
            .ToList();
        List<ReportFloorServiceModel> service = Enumerable.Range(1, floorCount)
            .Select(floor => new ReportFloorServiceModel(floor.ToString(), Enumerable.Repeat(true, elevatorCount).ToArray()))
            .ToList();
        List<ReportBuildingFloorModel> buildingFloors = Enumerable.Range(1, floorCount)
            .Select(floor => new ReportBuildingFloorModel(floor.ToString(), 4.2, (floor - 1) * 4.2, floor == 1 ? "Лобби" : "Офис",
                floor == 1 ? 0 : 100, floor == 1 ? 0 : 0.8, floor == 1 ? 0 : 80))
            .ToList();
        List<ReportTrafficFloorModel> trafficFloors = Enumerable.Range(1, floorCount)
            .Select(floor =>
            {
                double exactShare = 100d / Math.Max(100, (floorCount - 1) * 100) * 100d;
                return new ReportTrafficFloorModel(
                    floor.ToString(),
                    1,
                    floor == 1 ? "0" : "100",
                    floor == 1 ? "0" : "0,8",
                    floor == 1 ? "100% ↑" : $"{exactShare.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))}% ↓",
                    "—",
                    "—",
                    floor == 1 ? 100d : exactShare);
            })
            .ToList();
        ReportCriteriaProfileModel morning = new("Офис · 100 / 0 / 0", new(11, 40, 120), new(12, 30, 100), new(13, 25, 80));
        ReportCriteriaProfileModel lunch = new("Офис · 45 / 45 / 10", new(10, 40, 120), new(11, 40, 100), new(12, 25, 80));
        ReportCriteriaProfileModel hotel = new("Гостиница · 50 / 50 / 0", new(11, 40, 120), new(12, 40, 100), new(13, 25, 80));
        ReportCriteriaProfileModel residential = new("Жильё · 50 / 50 / 0", new(6, 60, 150), new(7, 60, 120), new(8, 40, 90));

        return new ReportDocumentModel(
            new ReportMetadataModel("Б. Тульская 10 БЦ · Группа 1 · утренний пик", "г. Москва, ул. Большая Тульская, 10", "R13",
                "Лесничий", new DateTime(2026, 8, 20), "Офисное здание", "Симуляционное моделирование"),
            new ReportAssessmentModel(5, "100 / 0 / 0", ElevateReportService.BuildCompactElevatorSummary(lifts), simulationCount, 30,
                simulation, display, new ReportAssessmentResultModel(13, simulation[^1].Wt, simulation[^1].Ttd,
                    simulation[^1].IntermediateStops, simulation[^1].LongWaitPercent, 5), morning.FiveStars),
            new ReportLiftGroupModel("На этаж назначения (DDS)", $"{floorCount} / {floorCount}", lifts, service),
            new ReportBuildingModel(floorCount, Math.Max(0, floorCount - 1), Math.Max(0, floorCount - 1) * 80,
                "0,8", $"{floorCount} / {floorCount}", buildingFloors),
            new ReportTrafficModel(100, 0, 0, simulationCount, display.Count, trafficFloors),
            new ReportCriteriaModel(morning.Name, [morning, lunch, hotel, residential],
                "Тип пассажиропотока (100 / 0 / 0)",
                "Результаты отчета действительны при исследовании теоретических сценариев движения вертикального транспорта с использованием оборудования, сервисов и инструментов планирования пассажиропотока MLT. Результаты отчета зависят от значений параметров работы оборудования, используемых в качестве исходных данных, и применимы только совместно с ними.\n\nРезультаты не следует интерпретировать как заявление или гарантию работоспособности какой-либо фактической системы вертикального транспорта. MLT ни при каких обстоятельствах не несёт ответственности за любой ущерб, причиненный или понесенный в связи с использованием результатов отчета. Запрещено копировать, воспроизводить или изменять результаты отчета, а также передавать их третьим лицам."));
    }
}
