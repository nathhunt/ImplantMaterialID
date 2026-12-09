using System;
using System.Collections.Generic;
using System.Linq;
using ImplantMaterialID.Models;
using Xunit;

namespace ImplantMaterialID.Tests
{
    /// <summary>
    /// Checks the generated tables against the phantom CSV they were generated from, so a stale or
    /// hand-edited PercentileReferenceData.cs is caught.
    /// </summary>
    public class PercentileReferenceDataTests
    {
        // Values in the generated file are rounded to 1 decimal place.
        private const double Rounding = 0.051;

        private static double Metric(PhantomRod r) => (r.P80Hu + r.P90Hu) / 2.0;

        private static IEnumerable<PhantomRod> Cell(int i, int j) =>
            PhantomData.Rods.Where(r => r.DiameterMm == PercentileReferenceData.DiametersMm[i]
                                        && Math.Round(r.PixelSizeMm, 3) == PercentileReferenceData.PixelSizesMm[j]);

        private static IEnumerable<(int i, int j)> AllCells()
        {
            for (int i = 0; i < PercentileReferenceData.DiametersMm.Length; i++)
                for (int j = 0; j < PercentileReferenceData.PixelSizesMm.Length; j++)
                    yield return (i, j);
        }

        [Fact]
        public void Axes_MatchTheCsv()
        {
            Assert.Equal(PhantomData.Rods.Select(r => r.DiameterMm).Distinct().OrderBy(d => d),
                         PercentileReferenceData.DiametersMm);
            Assert.Equal(PhantomData.Rods.Select(r => Math.Round(r.PixelSizeMm, 3)).Distinct().OrderBy(p => p),
                         PercentileReferenceData.PixelSizesMm);
            Assert.Equal(PhantomData.Rods.Select(r => r.ThresholdHu).Distinct().OrderBy(t => t),
                         PercentileReferenceData.CalibratedThresholdsHu);
        }

        [Fact]
        public void TablesHaveTheShapeOfTheAxes()
        {
            int nd = PercentileReferenceData.DiametersMm.Length, np = PercentileReferenceData.PixelSizesMm.Length;
            foreach (var t in new[] { PercentileReferenceData.CutoffHu, PercentileReferenceData.LowestTitaniumHu, PercentileReferenceData.HighestStainlessSteelHu })
            {
                Assert.Equal(nd, t.GetLength(0));
                Assert.Equal(np, t.GetLength(1));
            }
        }

        [Fact]
        public void EveryCell_MatchesARecomputationFromTheCsv()
        {
            foreach (var (i, j) in AllCells())
            {
                var rods = Cell(i, j).ToList();
                var ss = rods.Where(r => r.Material == LikelyMaterial.StainlessSteel).Select(Metric).ToList();
                var ti = rods.Where(r => r.Material == LikelyMaterial.Titanium).Select(Metric).ToList();
                Assert.NotEmpty(ss);
                Assert.NotEmpty(ti);

                Assert.Equal(Math.Sqrt(ss.Min() * ti.Max()), PercentileReferenceData.CutoffHu[i, j], Rounding);
                Assert.Equal(ti.Min(), PercentileReferenceData.LowestTitaniumHu[i, j], Rounding);
                Assert.Equal(ss.Max(), PercentileReferenceData.HighestStainlessSteelHu[i, j], Rounding);
            }
        }

        [Fact]
        public void EveryCutoff_SeparatesTheMetalsInItsCell()
        {
            foreach (var (i, j) in AllCells())
            {
                var rods = Cell(i, j).ToList();
                double cutoff = PercentileReferenceData.CutoffHu[i, j];

                Assert.True(rods.Where(r => r.Material == LikelyMaterial.Titanium).Max(Metric) < cutoff);
                Assert.True(rods.Where(r => r.Material == LikelyMaterial.StainlessSteel).Min(Metric) > cutoff);
                Assert.True(PercentileReferenceData.LowestTitaniumHu[i, j] < cutoff);
                Assert.True(cutoff < PercentileReferenceData.HighestStainlessSteelHu[i, j]);
            }
        }

        [Fact]
        public void Axes_AreStrictlyAscending()
        {
            foreach (var axis in new[] { PercentileReferenceData.DiametersMm, PercentileReferenceData.PixelSizesMm })
                for (int k = 1; k < axis.Length; k++)
                    Assert.True(axis[k] > axis[k - 1]);
        }
    }
}
