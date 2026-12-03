using Anachronism.Core;
using UnityEditor;
using UnityEngine;

namespace Anachronism.Editor
{
    [CustomPropertyDrawer(typeof(PercentAttribute))]
    public sealed class PercentDrawer : PropertyDrawer
    {
        private const float SuffixWidth = 28f;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.Float)
            {
                EditorGUI.PropertyField(position, property, label);
                return;
            }

            var percent = (PercentAttribute)attribute;
            label = EditorGUI.BeginProperty(position, label, property);
            Rect field = EditorGUI.PrefixLabel(position, label);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            var sliderRect = new Rect(field.x, field.y, field.width - SuffixWidth, field.height);
            var suffixRect = new Rect(sliderRect.xMax + 2f, field.y, SuffixWidth - 2f, field.height);

            EditorGUI.BeginChangeCheck();
            float value = EditorGUI.Slider(sliderRect, property.floatValue * 100f, 0f, percent.MaxPercent);
            if (EditorGUI.EndChangeCheck())
                property.floatValue = Mathf.Round(value * 10f) / 1000f;
            EditorGUI.LabelField(suffixRect, percent.Suffix);

            EditorGUI.indentLevel = indent;
            EditorGUI.EndProperty();
        }
    }
}
