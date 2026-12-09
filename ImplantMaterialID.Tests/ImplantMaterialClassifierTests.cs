using System;
using System.Linq;
using ImplantMaterialID.Models;
using Xunit;

namespace ImplantMaterialID.Tests
{
    public class ImplantMaterialClassifierTests
    {
        // A grid point (10 mm, 1.073 mm), so expected values are exact table entries.
        private const int D = 3, Px = 2;
        private static double Diameter => PercentileReferenceData.DiametersMm[D];
        private static double PixelSize => PercentileReferenceData.PixelSizesMm[Px];
        private static double Cutoff => PercentileReferenceData.CutoffHu[D, Px];
        private static double LowestTi => PercentileReferenceData.LowestTitaniumHu[D, Px];
        private static double HighestSs => PercentileReferenceData.HighestStainlessSteelHu[D, Px];

        /// <summary>Classify with P80 = P90 = metric, so avg(P80, P90) is exactly the value given.</summary>
        private static MaterialClassificationResult AtGridPoint(double metricHu, long voxels = 5000) =>
            ImplantMaterialClassifier.Classify(metricHu, metricHu, voxels, Diameter, PixelSize);

        // --- The phantom itself ---------------------------------------------------------------

        [Theory]
        [MemberData(nameof(PhantomData.RodCases), MemberType = typeof(PhantomData))]
        public void EveryPhantomRod_IsClassifiedCorrectly(string structureSet, string structure)
        {
            var rod = PhantomData.Find(structureSet, structure);

            var result = ImplantMaterialClassifier.Classify(rod.P80Hu, rod.P90Hu, rod.VoxelCount, rod.DiameterMm, rod.PixelSizeMm);

            Assert.Equal(rod.Material, result.Material);
            Assert.False(result.OutsideBothRanges);
            Assert.False(result.InGreyZone);
        }

        [Fact]
        public void PhantomRodsWithEnoughVoxels_AreHighConfidence()
        {
            foreach (var rod in PhantomData.Rods.Where(r => r.VoxelCount >= ImplantMaterialClassifier.LowVoxelCountWarning))
            {
                var result = ImplantMaterialClassifier.Classify(rod.P80Hu, rod.P90Hu, rod.VoxelCount, rod.DiameterMm, rod.PixelSizeMm);

                Assert.True(result.Confidence == ResultConfidence.High, $"{rod}: {string.Join(" | ", result.Warnings)}");
            }
        }

        [Fact]
        public void PhantomRods_AreAtLeast20PercentFromTheirCutoff()
        {
            foreach (var rod in PhantomData.Rods)
            {
                var result = ImplantMaterialClassifier.Classify(rod.P80Hu, rod.P90Hu, rod.VoxelCount, rod.DiameterMm, rod.PixelSizeMm);

                Assert.True(Math.Abs(result.MarginPercent) >= 20, $"{rod}: margin {result.MarginPercent:0.0}%");
            }
        }

        // --- Inputs and metric ------------------------------------------------------------------

        [Fact]
        public void InputsAreEchoedOnTheResult()
        {
            var r = ImplantMaterialClassifier.Classify(11000, 13000, 456, 9.5, 0.9);

            Assert.Equal(11000, r.P80Hu);
            Assert.Equal(13000, r.P90Hu);
            Assert.Equal(456, r.VoxelCount);
            Assert.Equal(9.5, r.DiameterMm);
            Assert.Equal(0.9, r.PixelSizeMm);
        }

        [Fact]
        public void Metric_IsTheAverageOfP80AndP90()
        {
            var r = ImplantMaterialClassifier.Classify(10000, 14000, 5000, Diameter, PixelSize);

            Assert.Equal(12000, r.MetricHu, 9);
        }

        // --- The cutoff ------------------------------------------------------------------------

        [Fact]
        public void AtGridPoint_CutoffAndRangesAreTableEntries()
        {
            var r = AtGridPoint(12000);

            Assert.Equal(Cutoff, r.CutoffHu, 6);
            Assert.Equal(LowestTi, r.LowestTitaniumHu, 6);
            Assert.Equal(HighestSs, r.HighestStainlessSteelHu, 6);
        }

        [Fact]
        public void BetweenGridPoints_CutoffIsInterpolatedOnALogScale()
        {
            // Halfway between 10 and 12 mm at a tabulated pixel size: geometric mean of the two entries.
            var r = ImplantMaterialClassifier.Classify(12000, 12000, 5000, 11, PixelSize);

            double expected = Math.Sqrt(PercentileReferenceData.CutoffHu[D, Px] * PercentileReferenceData.CutoffHu[D + 1, Px]);
            Assert.Equal(expected, r.CutoffHu, 6);
            Assert.DoesNotContain(r.Warnings, w => w.Contains("calibrated"));
        }

        [Fact]
        public void Cutoff_MovesWithDiameterAndPixelSize()
        {
            var thinCoarse = ImplantMaterialClassifier.Classify(12000, 12000, 5000, 4, 1.367);
            var thinFine = ImplantMaterialClassifier.Classify(12000, 12000, 5000, 4, 0.624);

            Assert.Equal(PercentileReferenceData.CutoffHu[0, 3], thinCoarse.CutoffHu, 6);
            Assert.Equal(PercentileReferenceData.CutoffHu[0, 0], thinFine.CutoffHu, 6);
            Assert.True(thinCoarse.CutoffHu < thinFine.CutoffHu);
        }

        [Fact]
        public void AboveCutoffIsStainlessSteel_AtOrBelowIsTitanium()
        {
            Assert.Equal(LikelyMaterial.StainlessSteel, AtGridPoint(Cutoff + 1).Material);
            Assert.Equal(LikelyMaterial.Titanium, AtGridPoint(Cutoff).Material);
            Assert.Equal(LikelyMaterial.Titanium, AtGridPoint(Cutoff - 1).Material);
        }

        [Fact]
        public void Margin_IsSignedPercentageFromCutoff()
        {
            Assert.Equal(20, AtGridPoint(Cutoff * 1.2).MarginPercent, 9);
            Assert.Equal(-30, AtGridPoint(Cutoff * 0.7).MarginPercent, 9);
        }

        [Fact]
        public void SideOfCutoffText_NamesTheMaterialOnThatSide()
        {
            Assert.Equal("Stainless steel", AtGridPoint(Cutoff * 1.3).SideOfCutoffText);
            Assert.Equal("Titanium", AtGridPoint(Cutoff * 0.75).SideOfCutoffText);
        }

        // --- Clear result ------------------------------------------------------------------------

        [Theory]
        [InlineData(1.3, LikelyMaterial.StainlessSteel)]
        [InlineData(0.75, LikelyMaterial.Titanium)]
        public void WellClearOfCutoff_IsHighConfidence(double fractionOfCutoff, LikelyMaterial expected)
        {
            var r = AtGridPoint(Cutoff * fractionOfCutoff);

            Assert.Equal(expected, r.Material);
            Assert.Equal(ResultConfidence.High, r.Confidence);
            Assert.Empty(r.Warnings);
        }

        // --- Grey zone ------------------------------------------------------------------------------

        [Theory]
        [InlineData(1.05, LikelyMaterial.StainlessSteel)]
        [InlineData(0.95, LikelyMaterial.Titanium)]
        [InlineData(1.0999, LikelyMaterial.StainlessSteel)]
        [InlineData(0.9001, LikelyMaterial.Titanium)]
        public void WithinTenPercentOfCutoff_ReportsNearerMaterialButIsFlagged(double fractionOfCutoff, LikelyMaterial expected)
        {
            var r = AtGridPoint(Cutoff * fractionOfCutoff);

            Assert.True(r.InGreyZone);
            Assert.Equal(expected, r.Material);
            Assert.Equal(ResultConfidence.ReviewRecommended, r.Confidence);
            Assert.Contains(r.Warnings, w => w.Contains("within 10% of the boundary"));
        }

        [Fact]
        public void GreyZone_IsTenPercentEitherSideOfCutoff()
        {
            var r = AtGridPoint(12000);

            Assert.Equal(Cutoff * 0.9, r.GreyZoneLowerHu, 6);
            Assert.Equal(Cutoff * 1.1, r.GreyZoneUpperHu, 6);
        }

        [Theory]
        [InlineData(1.11)]
        [InlineData(0.89)]
        public void JustOutsideGreyZone_IsNotFlagged(double fractionOfCutoff)
        {
            var r = AtGridPoint(Cutoff * fractionOfCutoff);

            Assert.False(r.InGreyZone);
            Assert.Equal(ResultConfidence.High, r.Confidence);
        }

        // --- Outside both metals' ranges ------------------------------------------------------------

        [Fact]
        public void OutsideRangeLimits_AreTheRangeSeenWidenedBy15Percent()
        {
            var r = AtGridPoint(12000);

            Assert.Equal(LowestTi * 0.85, r.OutsideRangeLowerHu, 6);
            Assert.Equal(HighestSs * 1.15, r.OutsideRangeUpperHu, 6);
        }

        [Fact]
        public void FarBelowTitanium_IsTitaniumButFlagged()
        {
            var r = AtGridPoint(LowestTi * 0.85 - 1);

            Assert.True(r.OutsideBothRanges);
            Assert.Equal(LikelyMaterial.Titanium, r.Material);
            Assert.Equal(ResultConfidence.ReviewRecommended, r.Confidence);
            Assert.Equal("Titanium", r.Headline);
            Assert.Single(r.Warnings);
            Assert.Contains("well below the lowest value measured for titanium", r.Warnings[0]);
        }

        [Fact]
        public void FarAboveStainlessSteel_IsStainlessSteelButFlagged()
        {
            var r = AtGridPoint(HighestSs * 1.15 + 1);

            Assert.True(r.OutsideBothRanges);
            Assert.Equal(LikelyMaterial.StainlessSteel, r.Material);
            Assert.Equal(ResultConfidence.ReviewRecommended, r.Confidence);
            Assert.Equal("Stainless steel", r.Headline);
            Assert.Single(r.Warnings);
            Assert.Contains("well above the highest value measured for stainless steel", r.Warnings[0]);
        }

        [Theory]
        [InlineData(0.86, LikelyMaterial.Titanium)]   // fraction of lowest Ti
        public void SlightlyBelowLowestTitanium_IsNotFlagged(double fractionOfLowestTi, LikelyMaterial expected)
        {
            var r = AtGridPoint(LowestTi * fractionOfLowestTi);

            Assert.False(r.OutsideBothRanges);
            Assert.Equal(expected, r.Material);
            Assert.Empty(r.Warnings);
        }

        [Fact]
        public void SlightlyAboveHighestStainlessSteel_IsNotFlagged()
        {
            var r = AtGridPoint(HighestSs * 1.14);

            Assert.False(r.OutsideBothRanges);
            Assert.Equal(LikelyMaterial.StainlessSteel, r.Material);
            Assert.Empty(r.Warnings);
        }

        [Fact]
        public void NonPositiveMetric_IsFlaggedTitaniumWithoutNaN()
        {
            var r = AtGridPoint(-500);

            Assert.Equal(LikelyMaterial.Titanium, r.Material);
            Assert.True(r.OutsideBothRanges);
            Assert.Equal(ResultConfidence.ReviewRecommended, r.Confidence);
            Assert.False(double.IsNaN(r.MarginPercent));
        }

        // --- Small structures -------------------------------------------------------------------------

        [Fact]
        public void FewerThan100Voxels_IsFlagged()
        {
            var r = AtGridPoint(Cutoff * 1.3, voxels: 99);

            Assert.Equal(LikelyMaterial.StainlessSteel, r.Material);
            Assert.Equal(ResultConfidence.ReviewRecommended, r.Confidence);
            Assert.Contains(r.Warnings, w => w.Contains("99 voxels"));
        }

        [Fact]
        public void Exactly100Voxels_IsNotFlagged()
        {
            var r = AtGridPoint(Cutoff * 1.3, voxels: 100);

            Assert.Empty(r.Warnings);
        }

        /// <summary>A value 30% above the cutoff at this diameter and pixel size: clear of the grey zone and inside the range.</summary>
        private static MaterialClassificationResult ClearlyStainlessSteelAt(double diameter, double pixelSize)
        {
            var cutoff = ImplantMaterialClassifier.Classify(1, 1, 5000, diameter, pixelSize).CutoffHu;
            return ImplantMaterialClassifier.Classify(cutoff * 1.3, cutoff * 1.3, 5000, diameter, pixelSize);
        }

        // --- Calibrated range ----------------------------------------------------------------------------

        [Theory]
        [InlineData(3.0, 1.0, "implant diameter entered")]
        [InlineData(20.0, 1.0, "implant diameter entered")]
        [InlineData(10.0, 0.5, "CT pixel size")]
        [InlineData(10.0, 1.5, "CT pixel size")]
        public void OutOfCalibratedRange_IsClampedAndFlagged(double diameter, double pixelSize, string flaggedInput)
        {
            var r = ClearlyStainlessSteelAt(diameter, pixelSize);

            Assert.Equal(ResultConfidence.ReviewRecommended, r.Confidence);
            Assert.Single(r.Warnings);
            Assert.Contains(flaggedInput, r.Warnings[0]);
        }

        [Fact]
        public void BelowCalibratedDiameter_UsesTheEdgeCutoff()
        {
            var r = ImplantMaterialClassifier.Classify(12000, 12000, 5000, 2, PixelSize);

            Assert.Equal(PercentileReferenceData.CutoffHu[0, Px], r.CutoffHu, 6);
        }

        [Fact]
        public void BothInputsOutOfRange_FlagsEachSeparately()
        {
            var r = ClearlyStainlessSteelAt(30, 2.0);

            Assert.Equal(2, r.Warnings.Count);
            Assert.Contains(r.Warnings, w => w.Contains("implant diameter entered"));
            Assert.Contains(r.Warnings, w => w.Contains("CT pixel size"));
        }

        [Theory]
        [InlineData(4.0, 0.624)]
        [InlineData(16.0, 1.367)]
        [InlineData(7.5, 0.9)]
        public void WithinCalibratedRange_IsNotFlagged(double diameter, double pixelSize)
        {
            var r = ClearlyStainlessSteelAt(diameter, pixelSize);

            Assert.Empty(r.Warnings);
        }
    }
}
