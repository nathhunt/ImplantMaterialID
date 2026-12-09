using System.Collections.Generic;

namespace ImplantMaterialID.Models
{
    public enum LikelyMaterial
    {
        StainlessSteel,
        Titanium,
        Indeterminate
    }

    public enum ResultConfidence
    {
        /// <summary>Clear of the cutoff and nothing was flagged.</summary>
        High,

        /// <summary>A material is reported, but something was flagged (grey zone, small structure, out of range).</summary>
        ReviewRecommended,

        /// <summary>Outside the range of both metals - no material is reported.</summary>
        Inconclusive
    }

    /// <summary>
    /// Output of the classifier: avg(P80, P90) compared with a cutoff that moves with the implant
    /// diameter and CT pixel size.
    /// </summary>
    public class MaterialClassificationResult
    {
        // --- Inputs ----------------------------------------------------------

        public double P80Hu { get; set; }
        public double P90Hu { get; set; }
        public long VoxelCount { get; set; }
        public double DiameterMm { get; set; }
        public double PixelSizeMm { get; set; }

        // --- Measurement against the cutoff ---------------------------------------

        /// <summary>avg(P80, P90) of the measured structure.</summary>
        public double MetricHu { get; set; }

        /// <summary>Cutoff for this diameter and pixel size: stainless steel above it, titanium at or below.</summary>
        public double CutoffHu { get; set; }

        /// <summary>Signed distance from the cutoff as a percentage of it: positive towards stainless steel.</summary>
        public double MarginPercent { get; set; }

        /// <summary>The grey zone around the cutoff, inside which the result is flagged.</summary>
        public double GreyZoneLowerHu { get; set; }
        public double GreyZoneUpperHu { get; set; }
        public bool InGreyZone { get; set; }

        /// <summary>The range seen for either metal at this diameter and pixel size: lowest titanium to highest stainless steel.</summary>
        public double LowestTitaniumHu { get; set; }
        public double HighestStainlessSteelHu { get; set; }

        /// <summary>
        /// The limits beyond which the value is treated as outside both metals' ranges (the range
        /// above, widened by <see cref="ImplantMaterialClassifier.OutsideRangeTolerance"/>).
        /// </summary>
        public double OutsideRangeLowerHu { get; set; }
        public double OutsideRangeUpperHu { get; set; }
        public bool OutsideBothRanges { get; set; }

        // --- Decision ------------------------------------------------------------

        /// <summary>The material on this side of the cutoff, or Indeterminate if outside both metals' ranges.</summary>
        public LikelyMaterial Material { get; set; }

        /// <summary>Reasons the result was flagged, shown on the result card.</summary>
        public List<string> Warnings { get; } = new List<string>();

        public bool HasWarnings => Warnings.Count > 0;

        // --- Plain-language presentation ------------------------------------------

        public ResultConfidence Confidence =>
            Material == LikelyMaterial.Indeterminate ? ResultConfidence.Inconclusive
            : Warnings.Count > 0 ? ResultConfidence.ReviewRecommended
            : ResultConfidence.High;

        /// <summary>The one-line answer, e.g. "Titanium" or "Unable to determine".</summary>
        public string Headline =>
            Material == LikelyMaterial.Indeterminate ? "Unable to determine" : Display(Material);

        public string ConfidenceLabel
        {
            get
            {
                switch (Confidence)
                {
                    case ResultConfidence.High: return "Clear result";
                    case ResultConfidence.ReviewRecommended: return "Result flagged";
                    default: return "Outside the range of either metal";
                }
            }
        }

        public string Explanation
        {
            get
            {
                switch (Confidence)
                {
                    case ResultConfidence.High:
                        return $"The implant's HU is clearly on the {Display(Material).ToLowerInvariant()} side of the " +
                               "boundary for this diameter and pixel size.";
                    case ResultConfidence.ReviewRecommended:
                        return $"The implant's HU points to {Display(Material).ToLowerInvariant()}, but the result is less " +
                               "certain than usual.";
                    default:
                        return "The implant's HU is outside the range measured for both stainless steel and titanium, " +
                               "so no material can be reported.";
                }
            }
        }

        /// <summary>The material on the measured side of the cutoff, even when the result is outside both ranges.</summary>
        public string SideOfCutoffText => Display(MetricHu > CutoffHu ? LikelyMaterial.StainlessSteel : LikelyMaterial.Titanium);

        public static string Display(LikelyMaterial material)
        {
            switch (material)
            {
                case LikelyMaterial.StainlessSteel: return "Stainless steel";
                case LikelyMaterial.Titanium: return "Titanium";
                default: return "Indeterminate";
            }
        }
    }
}
