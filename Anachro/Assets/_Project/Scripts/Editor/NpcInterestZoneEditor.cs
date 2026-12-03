using Anachronism.Npc;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;

namespace Anachronism.Editor
{
    [CustomEditor(typeof(NpcInterestZone))]
    public sealed class NpcInterestZoneEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle _boxHandle = new BoxBoundsHandle { axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Z };
        private readonly SphereBoundsHandle _circleHandle = new SphereBoundsHandle { axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Z };

        private void OnSceneGUI()
        {
            var zone = (NpcInterestZone)target;
            serializedObject.Update();
            bool isCircle = serializedObject.FindProperty("_shape").enumValueIndex == (int)NpcInterestShape.Circle;

            using (new Handles.DrawingScope(Matrix4x4.TRS(zone.transform.position, zone.transform.rotation, Vector3.one)))
            {
                if (isCircle)
                {
                    SerializedProperty radius = serializedObject.FindProperty("_radius");
                    _circleHandle.center = Vector3.zero;
                    _circleHandle.radius = radius.floatValue;
                    EditorGUI.BeginChangeCheck();
                    _circleHandle.DrawHandle();
                    if (!EditorGUI.EndChangeCheck())
                        return;

                    radius.floatValue = _circleHandle.radius;
                }
                else
                {
                    SerializedProperty size = serializedObject.FindProperty("_size");
                    _boxHandle.center = Vector3.zero;
                    _boxHandle.size = new Vector3(size.vector2Value.x, 0f, size.vector2Value.y);
                    EditorGUI.BeginChangeCheck();
                    _boxHandle.DrawHandle();
                    if (!EditorGUI.EndChangeCheck())
                        return;

                    // The transform is not part of serializedObject: its move needs its own undo record.
                    Undo.RecordObject(zone.transform, "Resize NPC interest zone");
                    zone.transform.position += zone.transform.rotation * _boxHandle.center;
                    size.vector2Value = new Vector2(_boxHandle.size.x, _boxHandle.size.z);
                }

                serializedObject.ApplyModifiedProperties();
            }
        }
    }
}
