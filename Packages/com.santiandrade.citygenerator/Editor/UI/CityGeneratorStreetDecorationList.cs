using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CityGenerator.Editor.UI
{
    /// <summary>
    /// List editor for <c>List&lt;StreetFurnitureEntry&gt;</c> and <c>List&lt;StreetSpanEntry&gt;</c>
    /// (SPEC 25): prefab, placement (furniture only), density and districts per row. Rows use plain
    /// controls that write their SerializedProperty directly, never <c>PropertyField</c>, for the
    /// reason given in <see cref="CityGeneratorDistrictList"/>, whose styling they share.
    /// </summary>
    internal class CityGeneratorStreetDecorationList : VisualElement
    {
        private readonly VisualElement rowsContainer;
        private readonly bool hasPlacement;
        private readonly Action onChanged;
        private SerializedProperty listProperty;

        public CityGeneratorStreetDecorationList(string entryName, bool hasPlacement, Action onChanged = null)
        {
            this.hasPlacement = hasPlacement;
            this.onChanged = onChanged;
            AddToClassList("cg-custom-place-list");

            rowsContainer = new VisualElement();
            rowsContainer.AddToClassList("cg-custom-place-list__rows");
            Add(rowsContainer);

            var addButton = new Button(AddEntry) { text = "+ Add " + entryName, tooltip = "Adds a new empty entry." };
            addButton.AddToClassList("cg-custom-place-list__add-button");
            Add(addButton);
        }

        public void Bind(SerializedProperty property)
        {
            listProperty = property;
            Rebuild();
        }

        private void AddEntry()
        {
            if (listProperty == null)
                return;

            listProperty.serializedObject.Update();
            int index = listProperty.arraySize;
            // InsertArrayElementAtIndex copies the previous element, so every field is reset.
            listProperty.InsertArrayElementAtIndex(index);
            SerializedProperty entry = listProperty.GetArrayElementAtIndex(index);
            entry.FindPropertyRelative("prefab").objectReferenceValue = null;
            entry.FindPropertyRelative("density").floatValue = 0.05f;
            entry.FindPropertyRelative("districts").ClearArray();
            if (hasPlacement)
                entry.FindPropertyRelative("placement").enumValueIndex = (int)StreetFurniturePlacement.Kerb;
            listProperty.serializedObject.ApplyModifiedProperties();
            Rebuild();
            onChanged?.Invoke();
        }

        private void Rebuild()
        {
            rowsContainer.Clear();
            if (listProperty == null)
                return;

            for (int i = 0; i < listProperty.arraySize; i++)
            {
                SerializedProperty entry = listProperty.GetArrayElementAtIndex(i);
                SerializedProperty prefab = entry.FindPropertyRelative("prefab");
                SerializedProperty density = entry.FindPropertyRelative("density");
                SerializedProperty districts = entry.FindPropertyRelative("districts");
                int capturedIndex = i;

                var row = new VisualElement();
                row.AddToClassList("cg-custom-place-list__row");

                var header = new VisualElement();
                header.AddToClassList("cg-custom-place-list__row-header");
                var prefabField = new ObjectField("Prefab") { objectType = typeof(GameObject), allowSceneObjects = false, value = prefab.objectReferenceValue, tooltip = prefab.tooltip };
                prefabField.AddToClassList("cg-field-row");
                prefabField.RegisterValueChangedCallback(evt => Write(prefab, () => prefab.objectReferenceValue = evt.newValue));
                header.Add(prefabField);
                var removeButton = new Button(() => RemoveEntryAt(capturedIndex)) { text = "×", tooltip = "Remove this entry from the list." };
                removeButton.AddToClassList("cg-custom-place-list__remove");
                header.Add(removeButton);
                row.Add(header);

                if (hasPlacement)
                {
                    SerializedProperty placement = entry.FindPropertyRelative("placement");
                    var placementField = new EnumField("Placement", (StreetFurniturePlacement)placement.enumValueIndex) { tooltip = placement.tooltip };
                    placementField.AddToClassList("cg-field-row");
                    placementField.RegisterValueChangedCallback(evt => Write(placement, () => placement.enumValueIndex = (int)(StreetFurniturePlacement)evt.newValue));
                    row.Add(placementField);
                }

                var densityField = new Slider("Density", 0f, 1f) { value = density.floatValue, showInputField = true, tooltip = density.tooltip };
                densityField.AddToClassList("cg-field-row");
                densityField.RegisterValueChangedCallback(evt => Write(density, () => density.floatValue = evt.newValue));
                row.Add(densityField);

                var districtsField = new TextField("Districts")
                {
                    value = string.Join(", ", ReadNames(districts)),
                    isDelayed = true,
                    tooltip = districts.tooltip + " Separate several names with commas.",
                };
                districtsField.AddToClassList("cg-field-row");
                districtsField.RegisterValueChangedCallback(evt => Write(districts, () => WriteNames(districts, evt.newValue)));
                row.Add(districtsField);

                rowsContainer.Add(row);
            }
        }

        private static IEnumerable<string> ReadNames(SerializedProperty names)
        {
            for (int i = 0; i < names.arraySize; i++)
                yield return names.GetArrayElementAtIndex(i).stringValue;
        }

        private static void WriteNames(SerializedProperty property, string text)
        {
            string[] names = text.Split(',').Select(name => name.Trim()).Where(name => name.Length > 0).ToArray();
            property.arraySize = names.Length;
            for (int i = 0; i < names.Length; i++)
                property.GetArrayElementAtIndex(i).stringValue = names[i];
        }

        private void Write(SerializedProperty property, Action write)
        {
            property.serializedObject.Update();
            write();
            property.serializedObject.ApplyModifiedProperties();
            onChanged?.Invoke();
        }

        private void RemoveEntryAt(int index)
        {
            if (listProperty == null || index < 0 || index >= listProperty.arraySize)
                return;

            listProperty.serializedObject.Update();
            listProperty.DeleteArrayElementAtIndex(index);
            listProperty.serializedObject.ApplyModifiedProperties();
            Rebuild();
            onChanged?.Invoke();
        }
    }
}
