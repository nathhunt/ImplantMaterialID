using System;

namespace ImplantMaterialID.Models
{
    /// <summary>
    /// Classifies a contoured rod as stainless steel or titanium from avg(P80, P90) of its voxel
    /// HU, compared with a cutoff that moves with the implant diameter and CT pixel size.
    ///
    /// The upper percentiles are dominated by voxels fully inside the metal, so they are much
    /// less affected than the mean or lower percentiles by partial-volume averaging at the rod's
    /// edge. Averaging P80 and P90 rather than using one reduces how much the result rests on a
    /// handful of tail voxels in small structures. Partial-volume averaging still pulls both
    /// metals' values down for thin rods and coarse pixels, so the cutoff moves with diameter and
    /// pixel size rather than being fixed (see README "Classification method").
    /// </summary>
    public static class ImplantMaterialClassifier
    {
        /// <summary>
        /// Within this fraction of the cutoff the result is flagged as less certain. In the phantom
        /// data, every rod within the calibrated range sits at least ~20% from its cutoff.
        /// </summary>
        public const double GreyZoneFraction = 0.10;

        /// <summary>
        /// Beyond this fraction below the lowest titanium value, or above the highest stainless steel
        /// value, seen in the phantom at this diameter and pixel size, the value is treated as outside
        /// both metals' ranges and no material is reported.
        /// </summary>
        public const double OutsideRangeTolerance = 0.15;

        /// <summary>
        /// Below this many voxels the upper percentiles rest on very few values (P90 of 100 voxels
        /// is set by ~10 of them), so the result is flagged as lower confidence.
        /// </summary>
        public const long LowVoxelCountWarning = 100;

        // The tables are interpolated on a log scale, so the cutoff moves by the same percentage
        // between grid points whichever way it is approached - matching how the cutoff itself is
        // defined (a geometric mean).
        private static readonly double[,] LogCutoff = Log(PercentileReferenceData.CutoffHu);
        private static readonly double[,] LogLowestTitanium = Log(PercentileReferenceData.LowestTitaniumHu);
        private static readonly double[,] LogHighestStainlessSteel = Log(PercentileReferenceData.HighestStainlessSteelHu);

        public static MaterialClassificationResult Classify(
            double p80Hu,
            double p90Hu,
            long voxelCount,
            double diameterMm,
            double pixelSizeMm)
        {
            var result = new MaterialClassificationResult
            {
                P80Hu = p80Hu,
                P90Hu = p90Hu,
                VoxelCount = voxelCount,
                DiameterMm = diameterMm,
                PixelSizeMm = pixelSizeMm,
            };

            var cutoff = LookupLog(LogCutoff, diameterMm, pixelSizeMm);
            double cutoffHu = Math.Exp(cutoff.Value);

            result.MetricHu = (p80Hu + p90Hu) / 2.0;
            result.CutoffHu = cutoffHu;
            result.MarginPercent = (result.MetricHu / cutoffHu - 1.0) * 100.0;
            result.GreyZoneLowerHu = cutoffHu * (1.0 - GreyZoneFraction);
            result.GreyZoneUpperHu = cutoffHu * (1.0 + GreyZoneFraction);
            result.InGreyZone = result.MetricHu > result.GreyZoneLowerHu && result.MetricHu < result.GreyZoneUpperHu;

            result.LowestTitaniumHu = Math.Exp(LookupLog(LogLowestTitanium, diameterMm, pixelSizeMm).Value);
            result.HighestStainlessSteelHu = Math.Exp(LookupLog(LogHighestStainlessSteel, diameterMm, pixelSizeMm).Value);
            result.OutsideRangeLowerHu = result.LowestTitaniumHu * (1.0 - OutsideRangeTolerance);
            result.OutsideRangeUpperHu = result.HighestStainlessSteelHu * (1.0 + OutsideRangeTolerance);
            result.OutsideBothRanges = result.MetricHu < result.OutsideRangeLowerHu || result.MetricHu > result.OutsideRangeUpperHu;

            if (result.OutsideBothRanges)
                result.Material = LikelyMaterial.Indeterminate;
            else
                result.Material = result.MetricHu > cutoffHu ? LikelyMaterial.StainlessSteel : LikelyMaterial.Titanium;

            if (result.MetricHu < result.OutsideRangeLowerHu)
            {
                result.Warnings.Add(
                    $"The HU ({result.MetricHu:0}) is well below the lowest value measured for titanium at this diameter " +
                    $"and pixel size ({result.LowestTitaniumHu:0} HU). The contour may include material that is not " +
                    "part of the implant.");
            }
            else if (result.MetricHu > result.OutsideRangeUpperHu)
            {
                result.Warnings.Add(
                    $"The HU ({result.MetricHu:0}) is well above the highest value measured for stainless steel at this " +
                    $"diameter and pixel size ({result.HighestStainlessSteelHu:0} HU). The implant may be a denser metal " +
                    "(e.g. cobalt-chrome).");
            }
            else if (result.InGreyZone)
            {
                result.Warnings.Add(
                    $"The HU ({result.MetricHu:0}) is within {GreyZoneFraction:0%} of the boundary between the two " +
                    $"metals for this diameter and pixel size ({cutoffHu:0} HU).");
            }

            if (voxelCount < LowVoxelCountWarning)
            {
                result.Warnings.Add(
                    $"The contour is very small ({voxelCount} voxels), so the measurement is based on only a few points " +
                    "and is more easily affected by image noise.");
            }

            AddClampWarning(result, cutoff.XClamped, "implant diameter entered", $"{diameterMm:0.#} mm", PercentileReferenceData.DiametersMm, "0", "mm");
            AddClampWarning(result, cutoff.YClamped, "CT pixel size", $"{pixelSizeMm:0.###} mm", PercentileReferenceData.PixelSizesMm, "0.###", "mm");

            return result;
        }

        private static InterpolationResult LookupLog(double[,] logGrid, double diameterMm, double pixelSizeMm) =>
            BilinearInterpolator.Interpolate(
                PercentileReferenceData.DiametersMm, PercentileReferenceData.PixelSizesMm, logGrid, diameterMm, pixelSizeMm);

        private static double[,] Log(double[,] grid)
        {
            var log = new double[grid.GetLength(0), grid.GetLength(1)];
            for (int i = 0; i < grid.GetLength(0); i++)
                for (int j = 0; j < grid.GetLength(1); j++)
                    log[i, j] = Math.Log(grid[i, j]);
            return log;
        }

        private static void AddClampWarning(MaterialClassificationResult result, bool clamped, string name, string value, double[] axis, string format, string unit)
        {
            if (!clamped)
                return;

            result.Warnings.Add(
                $"The {name} ({value}) is outside the range this tool was calibrated for " +
                $"({axis[0].ToString(format)}-{axis[axis.Length - 1].ToString(format)} {unit}), so the nearest calibrated value was used.");
        }
    }
}
