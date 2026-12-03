using UnityEngine;

namespace Anachronism.Core
{
    /// <summary>
    /// Shows a 0-1 float as a percentage slider in the inspector (0.25 → 25 %). The stored value stays between 0 and 1.
    /// </summary>
    public sealed class PercentAttribute : PropertyAttribute
    {
        public PercentAttribute(float maxPercent = 100f, string suffix = "%")
        {
            MaxPercent = maxPercent;
            Suffix = suffix;
        }

        public float MaxPercent { get; }
        public string Suffix { get; }
    }
}
