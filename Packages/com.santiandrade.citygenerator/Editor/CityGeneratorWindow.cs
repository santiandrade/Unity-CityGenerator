using System;
using System.Collections.Generic;
using CityGenerator.Editor.UI;
using CityGenerator.Runtime;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CityGenerator.Editor
{
    internal class CityGeneratorWindow : EditorWindow
    {
        private const string UiFolder = "Packages/com.santiandrade.citygenerator/Editor/UI/";
        private const string UxmlPath = UiFolder + "CityGeneratorWindow.uxml";
        private const string UssPath = UiFolder + "CityGeneratorWindow.uss";
        private const string UssDarkPath = UiFolder + "CityGeneratorWindow_Dark.uss";
        private const string UssLightPath = UiFolder + "CityGeneratorWindow_Light.uss";
        private const string ThumbnailPath = "Packages/com.santiandrade.citygenerator/Editor/ToolThumbnail.png";

        private const string TabCity = "city";

        // The Buildings and Districts cards share the same building icon in two colours, so they
        // read as related but distinct.
        private static readonly Color BuildingsIconColor = new Color(0.45f, 0.80f, 0.45f);
        private static readonly Color DistrictsIconColor = new Color(0.95f, 0.62f, 0.25f);
        private const string TabPlayer = "player";
        private const string TabTraffic = "traffic";
        private const string TabPedestrians = "pedestrians";
        private const string TabMinimap = "minimap";
        private const string TabAudio = "audio";

        private const string BuildNewSceneButtonTooltip = "Generate a new city and save it as the next free Assets/Scenes/City<N>.unity, leaving any currently open scene untouched.";
        private const string RebuildCurrentSceneButtonTooltip = "Delete the \"City\" object in the current scene and regenerate it with these settings. Camera and player are left untouched; the Directional Light keeps its position and shadows, but its yaw is corrected to -110 (roughly east-west sun) and its Day/Night Cycle is updated to match these settings.";

        // internal, not private: CityGeneratorSetDefaultsWindow (Assets/Editor/, outside the
        // package, in Assembly-CSharp-Editor) reads this to implement "Set Current Selection As
        // Default" — see Editor/AssemblyInfo.cs's InternalsVisibleTo.
        [SerializeField] internal CityGeneratorSettings settings = new();
        [SerializeField] private bool defaultsInitialized;

        // SPEC 24: the settings asset this window is linked to (or none). Serialized like
        // `settings`, so it survives domain reloads and the Editor layout.
        [SerializeField] internal CityGeneratorSettingsAsset linkedSettingsAsset;
        // Bumped (under Undo) every time `settings` is replaced wholesale by a load, so an Undo/Redo
        // that crosses a load can tell the UI must be rebuilt rather than just refreshed: the cards
        // were built against the previous settings' structure.
        [SerializeField] private int settingsLoadRevision;
        [NonSerialized] private int builtSettingsLoadRevision = -1;
        // Cache of the linked asset's JSON, keyed by the asset and its dirty count, so the Modified
        // check costs one ToJson (the window's) per settings change instead of two.
        [NonSerialized] private string linkedAssetJson;
        [NonSerialized] private CityGeneratorSettingsAsset linkedAssetJsonSource;
        [NonSerialized] private int linkedAssetJsonDirtyCount;
        [NonSerialized] private bool settingsModified;

        private ObjectField settingsAssetField;
        private Label settingsModifiedLabel;
        private Button revertSettingsButton;
        private Button loadFromSceneButton;
        private Button saveSettingsButton;
        private Button saveSettingsAsButton;

        private SerializedObject serializedWindow;

        // Populated by BuildUi; consulted by RefreshValidation to mark a card/field/tab as the
        // source of a validation issue, and to size badges/summaries live as the user edits.
        // Keyed by settings segment (e.g. "props") as the fallback resolution, plus an exact-path
        // override (e.g. "general.playerPrefab") for fields that were moved to a card whose own
        // segment differs from theirs (general.playerPrefab/inputActions now live in the Player card).
        private readonly Dictionary<string, CityGeneratorCard> cardsBySettingsSegment = new();
        private readonly Dictionary<string, CityGeneratorCard> cardsByExactPath = new();
        private readonly Dictionary<string, string> tabIdBySettingsSegment = new();
        private readonly Dictionary<string, string> tabIdByExactPath = new();
        private readonly List<RequiredRow> requiredRows = new();
        private CityGeneratorCard generalCard;
        private CityGeneratorCard buildingsCard;
        private CityGeneratorCard districtsCard;
        private CityGeneratorDistrictList districtList;
        private CityGeneratorCard vegetationCard;
        private CityGeneratorCard streetFurnitureCard;
        private CityGeneratorCard streetSpansCard;
        private CityGeneratorCard trafficCard;
        private CityGeneratorCard physicsCard;
        private CityGeneratorCard vehiclesCard;
        private CityGeneratorCard pedestriansCard;
        private CityGeneratorCard pedestrianSettingsCard;
        private CityGeneratorCard playerCard;
        private CityGeneratorCard playerSettingsCard;
        private CityGeneratorCard cameraCard;
        private CityGeneratorCard freeCameraCard;
        private CityGeneratorCard pedestrianBehaviourCard;
        private CityGeneratorCard crowdCard;
        private CityGeneratorCard customPlacesCard;
        private CityGeneratorCard customPedestriansCard;
        private CityGeneratorCard dayNightCard;
        private CityGeneratorCustomPlaceList customPlaceList;
        private CityGeneratorCustomPedestrianList customPedestrianList;
        private CityGeneratorCard minimapCard;
        private HelpBox minimapResolutionWarning;
        private HelpBox minimapViewRadiusWarning;
        private CityGeneratorCard ambienceCard;
        private CityGeneratorCard plazaAudioCard;
        private CityGeneratorTabBar tabBar;
        private HelpBox referenceSpeedMismatchWarning;
        private const string PlazaBoardHint = "Click a block above to toggle it as a plaza. Districts are shown in their colours and Custom Places as white squares. " + CityGeneratorGridPreview.AxisHint;
        private CityGeneratorGridPreview gridPreview;
        private Label gridPreviewCaption;
        private Label gridPreviewHint;
        private Button customizeButton;
        private VisualElement customSubmodeSelector;
        private Button defineAreaButton;
        private Button definePlazasButton;
        private VisualElement gridSizeSliders;
        // Local UI-only state (not persisted in GeneralSettings): which Customize submode is
        // active. Always reset to "Define City Area" on (re)entering Customize.
        private bool customAreaSubmode = true;
        private Label summaryLine;
        private HelpBox vehicleDensityWarning;
        private HelpBox pedestrianDensityWarning;
        private HelpBox isolatedBlocksWarning;
        private VisualElement validationPanel;
        private VisualElement resultPanel;
        private PropertyField seedField;
        private VisualElement vehiclePhysicsFields;
        private HelpBox physicsBetaWarning;
        private PropertyField rightTrafficLightField;
        private PropertyField leftTrafficLightField;
        private Button buildNewSceneButton;
        private Button rebuildCurrentSceneButton;

        private readonly struct RequiredRow
        {
            public readonly VisualElement row;
            public readonly Func<bool> isRequired;
            public readonly Func<bool> isEmpty;

            public RequiredRow(VisualElement row, Func<bool> isRequired, Func<bool> isEmpty)
            {
                this.row = row;
                this.isRequired = isRequired;
                this.isEmpty = isEmpty;
            }
        }

        [MenuItem("Tools/City Generator/Open")]
        private static void ShowWindow()
        {
            var window = GetWindow<CityGeneratorWindow>();
            window.titleContent = new GUIContent("City Generator");
            window.minSize = new Vector2(360f, 480f);
            window.Show();
        }

        /// <summary>
        /// Recalculates the pedestrian graph against the scene as it currently stands, without
        /// regenerating the city — the explicit re-bake (level 3 of the pruning described in the
        /// spec), useful after hand-editing/moving a building. Equivalent to the component's own
        /// "Rebuild Network" context menu, exposed here too since a generated city's
        /// PedestrianNetwork is buried inside the City/PedestrianNetwork group.
        /// </summary>
        [MenuItem("Tools/City Generator/Rebuild Pedestrian Network")]
        private static void RebuildPedestrianNetworkMenuItem()
        {
            var network = UnityEngine.Object.FindAnyObjectByType<PedestrianNetwork>();
            if (network == null)
            {
                EditorUtility.DisplayDialog(
                    "City Generator",
                    "No PedestrianNetwork found in the current scene. Generate a city first.",
                    "OK");
                return;
            }

            network.Build();
            Debug.Log("[City Generator] Pedestrian network rebuilt.");
        }

        /// <summary>
        /// SPEC 16: recaptures the minimap snapshot for the city/cities currently in the scene, at
        /// their current position -- fixes a minimap left out of sync after moving a
        /// CityGeneratorRoot by hand, without regenerating anything. See
        /// <see cref="CityGeneratorMinimapBuilder.RebuildMinimap"/> for the one-city/several-cities
        /// behaviour split.
        /// </summary>
        [MenuItem("Tools/City Generator/Rebuild Minimap")]
        private static void RebuildMinimapMenuItem()
        {
            CityGeneratorMinimapBuilder.RebuildMinimap(UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());
        }

        // Runs once per window instance (not on every domain reload's OnEnable, since
        // defaultsInitialized is itself serialized): AssetDatabase can't be touched from a field
        // initializer, so the tool's own reference-city prefabs are assigned here instead.
        private void OnEnable()
        {
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
            EditorApplication.projectChanged += OnProjectOrSceneChanged;
            UnityEditor.SceneManagement.EditorSceneManager.activeSceneChangedInEditMode += OnActiveSceneChanged;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;

            if (defaultsInitialized)
                return;

            CityGeneratorDefaultAssets.ApplyTo(settings);
            defaultsInitialized = true;
        }

        // Custom Pedestrians' node-graph pickers share one disposable preview GameObject
        // (CityGeneratorPedestrianPreview) across every entry -- destroy it when the window closes
        // instead of leaving a hidden HideAndDontSave object behind.
        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            EditorApplication.projectChanged -= OnProjectOrSceneChanged;
            UnityEditor.SceneManagement.EditorSceneManager.activeSceneChangedInEditMode -= OnActiveSceneChanged;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            customPedestrianList?.Dispose();
        }

        private void OnFocus()
        {
            RefreshSettingsBar();
        }

        private void OnActiveSceneChanged(UnityEngine.SceneManagement.Scene previous, UnityEngine.SceneManagement.Scene current)
        {
            RefreshSettingsBar();
        }

        private void OnSceneSaved(UnityEngine.SceneManagement.Scene scene)
        {
            RefreshSettingsBar();
        }

        private void OnProjectOrSceneChanged()
        {
            // The linked asset may have been reimported (e.g. a git pull) or deleted.
            linkedAssetJsonSource = null;
            RefreshSettingsBar();
        }

        /// <summary>
        /// SPEC 24: loading an asset replaces <see cref="settings"/> wholesale under Undo, so undoing
        /// or redoing across a load needs the UI rebuilt against the restored object; any other
        /// Undo/Redo (a field edit, Save, linking/unlinking) only needs the dynamic UI and the
        /// settings bar refreshed.
        /// </summary>
        private void OnUndoRedoPerformed()
        {
            linkedAssetJsonSource = null;
            if (serializedWindow == null)
                return;

            if (builtSettingsLoadRevision != settingsLoadRevision)
            {
                customPedestrianList?.Dispose();
                BuildUi();
                return;
            }

            serializedWindow.Update();
            RefreshDynamicUi();
        }

        private void CreateGUI()
        {
            BuildUi();
        }

        private void BuildUi()
        {
            // Clear() only removes children; it does not undo the previous Bind/
            // TrackSerializedObjectValue call on rootVisualElement itself. Without this Unbind,
            // rebuilding the UI (e.g. from ResetToDefaults) throws NotSupportedException when
            // TrackSerializedObjectValue tries to track a new SerializedObject on an element still
            // tracking the old one.
            rootVisualElement.Unbind();
            rootVisualElement.Clear();
            cardsBySettingsSegment.Clear();
            cardsByExactPath.Clear();
            tabIdBySettingsSegment.Clear();
            tabIdByExactPath.Clear();
            requiredRows.Clear();

            var visualTree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlPath);
            var baseStyle = AssetDatabase.LoadAssetAtPath<StyleSheet>(UssPath);
            var themeStyle = AssetDatabase.LoadAssetAtPath<StyleSheet>(EditorGUIUtility.isProSkin ? UssDarkPath : UssLightPath);
            if (visualTree == null || baseStyle == null || themeStyle == null)
            {
                rootVisualElement.Add(new Label("City Generator UI assets are missing from the package."));
                return;
            }

            visualTree.CloneTree(rootVisualElement);
            // Theme sheet first so the base sheet's var() lookups (--cg-*) resolve against it.
            rootVisualElement.styleSheets.Add(themeStyle);
            rootVisualElement.styleSheets.Add(baseStyle);

            serializedWindow = new SerializedObject(this);
            builtSettingsLoadRevision = settingsLoadRevision;

            BuildBanner();
            BuildSettingsBar();

            VisualElement tabsContainer = rootVisualElement.Q<VisualElement>("cg-tabs");
            VisualElement cityContainer = rootVisualElement.Q<VisualElement>("cg-cards-city");
            VisualElement playerContainer = rootVisualElement.Q<VisualElement>("cg-cards-player");
            VisualElement trafficContainer = rootVisualElement.Q<VisualElement>("cg-cards-traffic");
            VisualElement pedestriansContainer = rootVisualElement.Q<VisualElement>("cg-cards-pedestrians");
            VisualElement minimapContainer = rootVisualElement.Q<VisualElement>("cg-cards-minimap");
            VisualElement audioContainer = rootVisualElement.Q<VisualElement>("cg-cards-audio");

            tabBar = new CityGeneratorTabBar(tabsContainer);
            tabBar.AddTab(TabCity, "City", cityContainer);
            tabBar.AddTab(TabPlayer, "Player", playerContainer);
            tabBar.AddTab(TabTraffic, "Traffic", trafficContainer);
            tabBar.AddTab(TabPedestrians, "Pedestrians", pedestriansContainer);
            tabBar.AddTab(TabMinimap, "Minimap", minimapContainer);
            tabBar.AddTab(TabAudio, "Audio", audioContainer);

            BuildGeneralCard(cityContainer);
            BuildGroundCard(cityContainer);
            BuildPlazaCard(cityContainer);
            BuildBuildingsCard(cityContainer);
            BuildDistrictsCard(cityContainer);
            BuildVegetationCard(cityContainer);
            BuildPropsCard(cityContainer);
            BuildCustomPlacesCard(cityContainer);
            BuildDayNightCard(cityContainer);

            BuildPlayerCard(playerContainer);
            BuildPlayerSettingsCard(playerContainer);
            BuildCameraCard(playerContainer);
            BuildFreeCameraCard(playerContainer);

            BuildTrafficCard(trafficContainer);
            BuildPhysicsCard(trafficContainer);
            BuildVehiclesCard(trafficContainer);

            BuildPedestrianSettingsCard(pedestriansContainer);
            BuildPedestriansCard(pedestriansContainer);
            BuildCustomPedestriansCard(pedestriansContainer);
            BuildPedestrianBehaviourCard(pedestriansContainer);
            BuildCrowdCard(pedestriansContainer);

            BuildMinimapCard(minimapContainer);

            BuildAmbienceCard(audioContainer);
            BuildPlazaAudioCard(audioContainer);

            BuildFooter();

            rootVisualElement.Bind(serializedWindow);
            rootVisualElement.TrackSerializedObjectValue(serializedWindow, _ => RefreshDynamicUi());
            tabBar.RestoreSelection(TabCity);
            RefreshDynamicUi();
        }

        /// <summary>
        /// The header is the thumbnail at a fixed height (set in USS) regardless of window width,
        /// so a wide window doesn't let the banner eat the space needed for the actual parameters.
        /// The image is centered and cropped to fill that height via USS background-size/-position.
        /// </summary>
        private void BuildBanner()
        {
            var banner = rootVisualElement.Q<VisualElement>("cg-banner");
            var thumbnail = AssetDatabase.LoadAssetAtPath<Texture2D>(ThumbnailPath);
            if (thumbnail == null)
            {
                banner.style.display = DisplayStyle.None;
                return;
            }

            banner.style.backgroundImage = new StyleBackground(thumbnail);

            UnityEditor.PackageManager.PackageInfo packageInfo =
                UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(CityGeneratorWindow).Assembly);
            banner.tooltip = packageInfo != null ? $"City Generator v{packageInfo.version}" : "City Generator";
        }

        /// <summary>
        /// SPEC 24: the "Settings" bar between the banner and the tabs. The ObjectField is the
        /// asset picker itself (no Load button) and is deliberately left unbound: picking an asset
        /// goes through <see cref="OnSettingsAssetFieldChanged"/> so it can ask for confirmation
        /// and put the field back if the user cancels.
        /// </summary>
        private void BuildSettingsBar()
        {
            VisualElement bar = rootVisualElement.Q<VisualElement>("cg-settings-bar");
            if (bar == null)
                return;

            var row = new VisualElement();
            row.AddToClassList("cg-settings-bar__row");
            bar.Add(row);

            settingsAssetField = new ObjectField("Settings")
            {
                objectType = typeof(CityGeneratorSettingsAsset),
                allowSceneObjects = false,
                tooltip = "Settings asset linked to this window. Pick or drag one here to load it; set to None to unlink and keep the current settings.",
            };
            settingsAssetField.AddToClassList("cg-settings-bar__field");
            settingsAssetField.labelElement.style.minWidth = 56;
            settingsAssetField.SetValueWithoutNotify(linkedSettingsAsset);
            settingsAssetField.RegisterValueChangedCallback(OnSettingsAssetFieldChanged);
            row.Add(settingsAssetField);

            settingsModifiedLabel = new Label("Modified")
            {
                tooltip = "The window has changes that are not saved to the linked settings asset.",
            };
            settingsModifiedLabel.AddToClassList("cg-settings-bar__modified");
            row.Add(settingsModifiedLabel);

            var buttons = new VisualElement();
            buttons.AddToClassList("cg-settings-bar__buttons");
            bar.Add(buttons);

            revertSettingsButton = AddSettingsBarButton(buttons, "Revert", RevertSettings,
                "Reload the linked settings asset, discarding the window's unsaved changes.");
            loadFromSceneButton = AddSettingsBarButton(buttons, "Load From Scene", LoadSettingsFromActiveScene,
                "Load and link the settings asset written next to the active scene when its city was generated (<Scene>/<Scene>" + CityGeneratorSettingsAssetPaths.SettingsAssetSuffix + ").");
            saveSettingsButton = AddSettingsBarButton(buttons, "Save", SaveSettingsToLinkedAsset,
                "Write the window's settings into the linked settings asset.");
            saveSettingsAsButton = AddSettingsBarButton(buttons, "Save As...", SaveSettingsAs,
                "Write the window's settings into a new settings asset and link the window to it.");
        }

        private static Button AddSettingsBarButton(VisualElement parent, string text, Action onClick, string tooltip)
        {
            var button = new Button(onClick) { text = text, tooltip = tooltip };
            button.AddToClassList("cg-settings-bar__button");
            parent.Add(button);
            return button;
        }

        /// <summary>
        /// Recomputes Modified (window JSON vs. the linked asset's JSON) and the enabled state of
        /// every settings bar button. Called after every settings change from
        /// <see cref="RefreshDynamicUi"/>, plus on focus, project and scene changes.
        /// </summary>
        private void RefreshSettingsBar()
        {
            if (settingsAssetField == null)
                return;

            // A linked asset deleted from the Project compares equal to null from here on.
            if (linkedSettingsAsset == null && !ReferenceEquals(linkedSettingsAsset, null))
                linkedSettingsAsset = null;

            settingsAssetField.SetValueWithoutNotify(linkedSettingsAsset);
            settingsModified = IsModifiedAgainstLinkedAsset();

            settingsModifiedLabel.style.display = settingsModified ? DisplayStyle.Flex : DisplayStyle.None;
            revertSettingsButton.SetEnabled(linkedSettingsAsset != null && settingsModified);
            saveSettingsButton.SetEnabled(linkedSettingsAsset != null && settingsModified);
            loadFromSceneButton.SetEnabled(FindActiveSceneSettingsAsset() != null);
        }

        /// <summary>True when a settings asset is linked and the window's settings differ from it.</summary>
        internal bool IsModifiedAgainstLinkedAsset()
        {
            if (linkedSettingsAsset == null)
                return false;

            int dirtyCount = EditorUtility.GetDirtyCount(linkedSettingsAsset);
            if (linkedAssetJsonSource != linkedSettingsAsset || linkedAssetJsonDirtyCount != dirtyCount || linkedAssetJson == null)
            {
                linkedAssetJson = CityGeneratorSettingsAsset.ToJson(linkedSettingsAsset.settings);
                linkedAssetJsonSource = linkedSettingsAsset;
                linkedAssetJsonDirtyCount = dirtyCount;
            }

            return CityGeneratorSettingsAsset.ToJson(settings) != linkedAssetJson;
        }

        /// <summary>
        /// Whether replacing the window's settings would lose something: with an asset linked,
        /// whether the window is Modified; with none, whether the settings differ from the package
        /// defaults -- they aren't stored in any asset, so anything but the defaults would be lost.
        /// </summary>
        private bool HasUnsavedSettings()
        {
            if (linkedSettingsAsset != null)
                return IsModifiedAgainstLinkedAsset();

            var defaults = new CityGeneratorSettings();
            CityGeneratorDefaultAssets.ApplyTo(defaults);
            return CityGeneratorSettingsAsset.ToJson(settings) != CityGeneratorSettingsAsset.ToJson(defaults);
        }

        private bool ConfirmReplaceSettings()
        {
            if (!HasUnsavedSettings())
                return true;

            string message = linkedSettingsAsset != null
                ? $"The window has changes not saved to '{linkedSettingsAsset.name}'. Replacing the settings discards them."
                : "The window's current settings are not saved in any settings asset. Replacing them discards them.";
            return EditorUtility.DisplayDialog("City Generator - Unsaved Settings", message, "Discard Changes", "Cancel");
        }

        private void OnSettingsAssetFieldChanged(ChangeEvent<UnityEngine.Object> evt)
        {
            var asset = evt.newValue as CityGeneratorSettingsAsset;
            if (asset == linkedSettingsAsset)
                return;

            if (asset == null)
            {
                // Unlink only: the window keeps its current settings and loads nothing.
                Undo.RecordObject(this, "Unlink City Generator Settings");
                linkedSettingsAsset = null;
                RefreshSettingsBar();
                return;
            }

            if (!TryLoadSettingsAsset(asset, "Load City Generator Settings"))
                settingsAssetField.SetValueWithoutNotify(linkedSettingsAsset);
        }

        private void RevertSettings()
        {
            if (linkedSettingsAsset == null || !ConfirmReplaceSettings())
                return;

            RevertToLinkedAsset();
        }

        /// <summary>Revert without the confirmation dialog: reloads the linked asset, discarding the window's changes.</summary>
        internal void RevertToLinkedAsset()
        {
            if (linkedSettingsAsset != null)
                LoadSettingsAsset(linkedSettingsAsset, "Revert City Generator Settings");
        }

        private void LoadSettingsFromActiveScene()
        {
            CityGeneratorSettingsAsset asset = FindActiveSceneSettingsAsset();
            if (asset == null)
            {
                RefreshSettingsBar();
                return;
            }

            TryLoadSettingsAsset(asset, "Load City Generator Settings From Scene");
        }

        /// <summary>The active scene's per-scene settings asset, or null if it is unsaved or has none.</summary>
        private static CityGeneratorSettingsAsset FindActiveSceneSettingsAsset()
        {
            string path = CityGeneratorSettingsAssetPaths.ForScene(UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene().path);
            return path == null ? null : AssetDatabase.LoadAssetAtPath<CityGeneratorSettingsAsset>(path);
        }

        /// <summary>
        /// Asks for confirmation if the window has unsaved settings, then loads <paramref name="asset"/>.
        /// Returns false, changing nothing, if the user cancels.
        /// </summary>
        internal bool TryLoadSettingsAsset(CityGeneratorSettingsAsset asset, string undoName)
        {
            if (asset == null || !ConfirmReplaceSettings())
                return false;

            LoadSettingsAsset(asset, undoName);
            return true;
        }

        /// <summary>
        /// Replaces the window's settings with a deep copy of <paramref name="asset"/>'s and links
        /// it, under Undo (no confirmation: see <see cref="TryLoadSettingsAsset"/>).
        /// </summary>
        internal void LoadSettingsAsset(CityGeneratorSettingsAsset asset, string undoName = "Load City Generator Settings")
        {
            Undo.RecordObject(this, undoName);
            customPedestrianList?.Dispose();
            settings = asset.CopySettings();
            linkedSettingsAsset = asset;
            settingsLoadRevision++;
            linkedAssetJsonSource = null;
            asset.WarnIfFromNewerPackageVersion();

            if (serializedWindow != null)
                BuildUi();
        }

        /// <summary>Writes the window's settings into the linked asset, under Undo on the asset.</summary>
        internal void SaveSettingsToLinkedAsset()
        {
            if (linkedSettingsAsset == null)
                return;

            Undo.RecordObject(linkedSettingsAsset, "Save City Generator Settings");
            linkedSettingsAsset.Store(settings);
            EditorUtility.SetDirty(linkedSettingsAsset);
            AssetDatabase.SaveAssetIfDirty(linkedSettingsAsset);
            linkedAssetJsonSource = null;
            RefreshSettingsBar();
        }

        private void SaveSettingsAs()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "Save City Generator Settings",
                "CityGeneratorSettings",
                "asset",
                "Choose where to save these City Generator settings.",
                GetSaveAsDefaultFolder());
            if (string.IsNullOrEmpty(path))
                return;

            SaveSettingsAsAt(path);
        }

        /// <summary>
        /// Save As without the file panel: writes the window's settings to <paramref name="path"/>
        /// (overwriting a settings asset already there in place, so it keeps its GUID) and links it.
        /// </summary>
        internal CityGeneratorSettingsAsset SaveSettingsAsAt(string path)
        {
            var existing = AssetDatabase.LoadAssetAtPath<CityGeneratorSettingsAsset>(path);
            CityGeneratorSettingsAsset asset;
            if (existing != null)
            {
                Undo.RecordObject(existing, "Save City Generator Settings");
                asset = CityGeneratorSettingsAsset.WriteAt(settings, path);
            }
            else
            {
                asset = CityGeneratorSettingsAsset.WriteAt(settings, path);
            }

            Undo.RecordObject(this, "Link City Generator Settings");
            linkedSettingsAsset = asset;
            linkedAssetJsonSource = null;
            RefreshSettingsBar();
            return asset;
        }

        /// <summary>
        /// Save As proposes the active scene's own folder when it is a generated city (its
        /// per-scene folder if it already exists, where the generation wrote its settings asset),
        /// and <c>Assets/</c> otherwise.
        /// </summary>
        private static string GetSaveAsDefaultFolder()
        {
            UnityEngine.SceneManagement.Scene scene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(scene.path) || CityGeneratorSceneBuilder.FindAllCityRoots(scene).Count == 0)
                return "Assets";

            string sceneAssetFolder = CityGeneratorSettingsAssetPaths.SceneAssetFolder(scene.path);
            if (AssetDatabase.IsValidFolder(sceneAssetFolder))
                return sceneAssetFolder;

            string sceneFolder = System.IO.Path.GetDirectoryName(scene.path)?.Replace('\\', '/');
            return string.IsNullOrEmpty(sceneFolder) ? "Assets" : sceneFolder;
        }

        /// <summary>
        /// After a successful generation: links the window to the scene's freshly written settings
        /// asset. The window's settings are what was just written, so it is left unmodified. With an
        /// unsaved scene nothing was written and the current link is kept.
        /// </summary>
        private void LinkToGeneratedSceneAsset(string scenePath)
        {
            string path = CityGeneratorSettingsAssetPaths.ForScene(scenePath);
            var asset = path == null ? null : AssetDatabase.LoadAssetAtPath<CityGeneratorSettingsAsset>(path);
            if (asset == null)
                return;

            linkedSettingsAsset = asset;
            linkedAssetJsonSource = null;
            RefreshSettingsBar();
        }

        /// <summary>
        /// Opens the window (or focuses it) and loads <paramref name="asset"/>, asking for
        /// confirmation first if the window has unsaved settings. Used by the settings asset's
        /// Inspector ("Open in City Generator").
        /// </summary>
        internal static void OpenWithSettingsAsset(CityGeneratorSettingsAsset asset)
        {
            ShowWindow();
            var window = GetWindow<CityGeneratorWindow>();
            window.TryLoadSettingsAsset(asset, "Open City Generator Settings");
        }

        private void BuildGeneralCard(VisualElement parent)
        {
            generalCard = AddCard(parent, "general", "General Options", "d_SceneAsset Icon", defaultExpanded: true, TabCity);
            VisualElement content = generalCard.ContentContainer;

            var gridHeaderRow = new VisualElement();
            gridHeaderRow.AddToClassList("cg-grid-header-row");
            content.Add(gridHeaderRow);

            customSubmodeSelector = new VisualElement();
            customSubmodeSelector.AddToClassList("cg-grid-submode-selector");
            defineAreaButton = new Button(() => SetCustomAreaSubmode(true)) { text = "Define City Area" };
            definePlazasButton = new Button(() => SetCustomAreaSubmode(false)) { text = "Define Plazas" };
            customSubmodeSelector.Add(defineAreaButton);
            customSubmodeSelector.Add(definePlazasButton);
            gridHeaderRow.Add(customSubmodeSelector);

            var headerSpacer = new VisualElement();
            headerSpacer.AddToClassList("cg-grid-header-row__spacer");
            gridHeaderRow.Add(headerSpacer);

            customizeButton = new Button(ToggleCustomizeMode) { text = "Customize" };
            customizeButton.tooltip = "Replace the rectangular grid with a hand-edited, arbitrarily shaped city footprint.";
            gridHeaderRow.Add(customizeButton);

            gridPreview = new CityGeneratorGridPreview();
            gridPreview.AddToClassList("cg-grid-preview--main");
            gridPreview.Bind(FindProperty("general.plazaCells"), RefreshDynamicUi);
            gridPreview.SetOccupancy(serializedWindow.FindProperty("settings"), CityGeneratorGridOccupancyOwner.Plazas);
            content.Add(gridPreview);
            gridPreviewCaption = new Label();
            gridPreviewCaption.AddToClassList("cg-grid-preview__caption");
            content.Add(gridPreviewCaption);
            gridPreviewHint = new Label(PlazaBoardHint);
            gridPreviewHint.AddToClassList("cg-grid-preview__caption");
            content.Add(gridPreviewHint);

            gridSizeSliders = new VisualElement();
            gridSizeSliders.Add(CreateIntSlider(FindProperty("general.gridWidth"), "Grid Width", CityGeneratorConstants.MinGridSize, CityGeneratorConstants.MaxGridSize));
            gridSizeSliders.Add(CreateIntSlider(FindProperty("general.gridHeight"), "Grid Height", CityGeneratorConstants.MinGridSize, CityGeneratorConstants.MaxGridSize));
            content.Add(gridSizeSliders);
            content.Add(CreateIntSlider(FindProperty("general.buildingsPerBlock"), "Buildings Per Block", 0, CityGeneratorConstants.MaxBuildingSlotsPerBlock));

            content.Add(CreateField("general.useCustomSeed", "Custom Seed"));
            PropertyField seedField = CreateField("general.seed", "Seed");
            content.Add(seedField);
            // Visibility only, re-applied every RefreshDynamicUi pass (see below) rather than a
            // dedicated poll, since a settings change already triggers that refresh.
            this.seedField = seedField;
        }

        /// <summary>
        /// "Customize"/"Exit Customize": the single deliberate blocking dialog in the tool, since
        /// entering Customize mode is destructive (resets customBlockCells/plazaCells).
        /// </summary>
        private void ToggleCustomizeMode()
        {
            SerializedProperty useCustomGridProperty = FindProperty("general.useCustomGrid");
            useCustomGridProperty.serializedObject.Update();

            if (!useCustomGridProperty.boolValue)
            {
                if (!EditorUtility.DisplayDialog("Enter Customize mode?", "This resets the current grid", "Continue", "Cancel"))
                    return;

                SerializedProperty customBlockCellsProperty = FindProperty("general.customBlockCells");
                SerializedProperty plazaCellsProperty = FindProperty("general.plazaCells");
                customBlockCellsProperty.ClearArray();
                int centre = CityGeneratorConstants.MaxGridSize / 2;
                customBlockCellsProperty.InsertArrayElementAtIndex(0);
                customBlockCellsProperty.GetArrayElementAtIndex(0).vector2IntValue = new Vector2Int(centre, centre);
                plazaCellsProperty.ClearArray();
                useCustomGridProperty.boolValue = true;
                customAreaSubmode = true;
            }
            else
            {
                useCustomGridProperty.boolValue = false;
            }

            useCustomGridProperty.serializedObject.ApplyModifiedProperties();
            RefreshDynamicUi();
        }

        private void SetCustomAreaSubmode(bool defineArea)
        {
            customAreaSubmode = defineArea;
            RefreshDynamicUi();
        }

        private void BuildGroundCard(VisualElement parent)
        {
            CityGeneratorCard card = AddCard(parent, "ground", "Ground", "d_Terrain Icon", defaultExpanded: false, TabCity);
            AddRequiredField(card.ContentContainer, "ground.roadBasePrefab", "Road Base Prefab", () => true);
            AddRequiredField(card.ContentContainer, "ground.sidewalkPrefab", "Sidewalk Prefab", () => true);
            AddRequiredField(card.ContentContainer, "ground.roadLinePrefab", "Road Line Prefab", () => true);
            AddRequiredField(card.ContentContainer, "ground.crosswalkLinePrefab", "Crosswalk Line Prefab", () => true);
            AddRequiredField(card.ContentContainer, "ground.emptyBlockPrefab", "Empty Block Prefab (custom grids only)",
                () => FindProperty("general.useCustomGrid").boolValue);
        }

        private void BuildPlazaCard(VisualElement parent)
        {
            CityGeneratorCard card = AddCard(parent, "plaza", "Plazas", "d_Prefab Icon", defaultExpanded: false, TabCity);
            card.ContentContainer.Add(CreateField("plaza.centerpiecePrefab"));
            AddRequiredField(card.ContentContainer, "plaza.lawnPrefab", "Lawn Prefab (if any plaza block is selected)",
                () => FindProperty("general.plazaCells").arraySize > 0);
            card.ContentContainer.Add(CreateField("plaza.benchPrefab"));
            AddPrefabGrid(card.ContentContainer, "plaza.centerpieceVariants", "Centerpiece Variants");
            AddPrefabGrid(card.ContentContainer, "plaza.lawnVariants", "Lawn Variants");
            AddPrefabGrid(card.ContentContainer, "plaza.benchVariants", "Bench Variants");
            AddPrefabGrid(card.ContentContainer, "plaza.vegetationPrefabs", "Vegetation Prefabs (empty: same as the streets)");
            card.ContentContainer.Add(CreateField("plaza.vegetationDensity"));
        }

        private void BuildBuildingsCard(VisualElement parent)
        {
            buildingsCard = AddCard(parent, "buildingPrefabs", "Buildings", CityGeneratorUiIcons.Building, defaultExpanded: false, TabCity, iconColor: BuildingsIconColor);
            var grid = new CityGeneratorPrefabGrid(RefreshDynamicUi);
            grid.Bind(FindProperty("buildingPrefabs"));
            buildingsCard.ContentContainer.Add(grid);
        }

        private void BuildDistrictsCard(VisualElement parent)
        {
            districtsCard = AddCard(parent, "districts", "Districts", CityGeneratorUiIcons.Building, defaultExpanded: false, TabCity, iconColor: DistrictsIconColor);
            districtList = new CityGeneratorDistrictList(() => FindProperty("general.buildingsPerBlock").intValue, RefreshDynamicUi);
            districtList.Bind(FindProperty("districts"));
            districtsCard.ContentContainer.Add(districtList);
        }

        private void BuildVegetationCard(VisualElement parent)
        {
            vegetationCard = AddCard(parent, "vegetation", "Vegetation", "d_tree_icon", defaultExpanded: false, TabCity);
            var grid = new CityGeneratorPrefabGrid(RefreshDynamicUi);
            grid.Bind(FindProperty("vegetation.prefabs"));
            vegetationCard.ContentContainer.Add(grid);
            vegetationCard.ContentContainer.Add(CreateField("vegetation.density"));
        }

        private void BuildTrafficCard(VisualElement parent)
        {
            trafficCard = AddCard(parent, "traffic", "Traffic", "d_WheelCollider Icon", defaultExpanded: true, TabTraffic);
            VisualElement content = trafficCard.ContentContainer;

            content.Add(CreateField("general.includeTraffic", "Enabled"));
            content.Add(CreateField("general.vehicleCount", "Vehicle Count"));
            vehicleDensityWarning = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            vehicleDensityWarning.style.display = DisplayStyle.None;
            content.Add(vehicleDensityWarning);

            RegisterCardPathAlias("general.includeTraffic", trafficCard, TabTraffic);
            RegisterCardPathAlias("general.vehicleCount", trafficCard, TabTraffic);
        }

        private void BuildPhysicsCard(VisualElement parent)
        {
            physicsCard = AddCard(parent, "physics", "Physics", "d_PhysicsMaterial Icon", defaultExpanded: false, TabTraffic, isBeta: true);
            VisualElement content = physicsCard.ContentContainer;

            content.Add(CreateField("general.enablePhysics", "Enable Physics"));

            physicsBetaWarning = new HelpBox(
                "Enable Physics is a BETA feature: it may cause unexpected vehicle behaviour. For "
                + "reliable results, avoid a high vehicle count relative to the generated city's size.",
                HelpBoxMessageType.Info);
            content.Add(physicsBetaWarning);

            vehiclePhysicsFields = new VisualElement();
            vehiclePhysicsFields.Add(CreateField("vehiclePhysics.mass", "Mass"));
            vehiclePhysicsFields.Add(CreateField("vehiclePhysics.drag", "Drag"));
            vehiclePhysicsFields.Add(CreateField("vehiclePhysics.angularDrag", "Angular Drag"));
            vehiclePhysicsFields.Add(CreateField("vehiclePhysics.physicMaterial", "Physic Material"));
            content.Add(vehiclePhysicsFields);

            RegisterCardPathAlias("general.enablePhysics", physicsCard, TabTraffic);
            RegisterCardPathAlias("vehiclePhysics.mass", physicsCard, TabTraffic);
            RegisterCardPathAlias("vehiclePhysics.drag", physicsCard, TabTraffic);
            RegisterCardPathAlias("vehiclePhysics.angularDrag", physicsCard, TabTraffic);
            RegisterCardPathAlias("vehiclePhysics.physicMaterial", physicsCard, TabTraffic);
        }

        private void BuildVehiclesCard(VisualElement parent)
        {
            vehiclesCard = AddCard(parent, "vehicles", "Vehicles", "d_WheelCollider Icon", defaultExpanded: false, TabTraffic);
            var list = new CityGeneratorWeightedPrefabList(RefreshDynamicUi);
            list.Bind(FindProperty("vehicles"));
            vehiclesCard.ContentContainer.Add(list);
        }

        private void BuildPedestrianSettingsCard(VisualElement parent)
        {
            pedestrianSettingsCard = AddCard(parent, "pedestrianSettings", "Pedestrian Settings", "d_Avatar Icon", defaultExpanded: true, TabPedestrians);
            VisualElement content = pedestrianSettingsCard.ContentContainer;

            content.Add(CreateField("general.includePedestrians", "Enabled"));
            content.Add(CreateField("general.pedestrianCount", "Pedestrian Count"));
            pedestrianDensityWarning = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            pedestrianDensityWarning.style.display = DisplayStyle.None;
            content.Add(pedestrianDensityWarning);
            isolatedBlocksWarning = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            isolatedBlocksWarning.style.display = DisplayStyle.None;
            content.Add(isolatedBlocksWarning);

            RegisterCardPathAlias("general.includePedestrians", pedestrianSettingsCard, TabPedestrians);
            RegisterCardPathAlias("general.pedestrianCount", pedestrianSettingsCard, TabPedestrians);
        }

        private void BuildPedestriansCard(VisualElement parent)
        {
            pedestriansCard = AddCard(parent, "pedestrians", "Pedestrians", "d_Avatar Icon", defaultExpanded: true, TabPedestrians);
            var list = new CityGeneratorWeightedPrefabList(RefreshDynamicUi);
            list.Bind(FindProperty("pedestrians"));
            pedestriansCard.ContentContainer.Add(list);
        }

        private void BuildCustomPedestriansCard(VisualElement parent)
        {
            customPedestriansCard = AddCard(parent, "customPedestrians", "Custom Pedestrians", "d_Avatar Icon", defaultExpanded: false, TabPedestrians);
            customPedestrianList = new CityGeneratorCustomPedestrianList(RefreshDynamicUi);
            customPedestrianList.Bind(FindProperty("customPedestrians"));
            customPedestriansCard.ContentContainer.Add(customPedestrianList);
        }

        private void BuildPropsCard(VisualElement parent)
        {
            CityGeneratorCard card = AddCard(parent, "props", "Props", "d_Light Icon", defaultExpanded: false, TabCity);
            // Only the prefab for the selected side is shown (see RefreshDynamicUi); the other one
            // keeps its value so switching side back and forth never loses a custom prefab.
            card.ContentContainer.Add(CreateField("props.trafficLightSide", "Traffic Light Side"));
            rightTrafficLightField = AddRequiredField(card.ContentContainer, "props.rightTrafficLightPrefab", "Right Traffic Light Prefab (if Include Traffic)",
                () => FindProperty("general.includeTraffic").boolValue && !IsLeftTrafficLightSide());
            leftTrafficLightField = AddRequiredField(card.ContentContainer, "props.leftTrafficLightPrefab", "Left Traffic Light Prefab (if Include Traffic)",
                () => FindProperty("general.includeTraffic").boolValue && IsLeftTrafficLightSide());
            card.ContentContainer.Add(CreateField("props.lampPrefab"));
            card.ContentContainer.Add(CreateField("props.lampDensity"));
            card.ContentContainer.Add(CreateField("props.binPrefab"));
            card.ContentContainer.Add(CreateField("props.binDensity"));
            AddPrefabGrid(card.ContentContainer, "props.lampVariants", "Lamp Variants");
            AddPrefabGrid(card.ContentContainer, "props.binVariants", "Bin Variants");

            streetFurnitureCard = AddCard(parent, "streetFurniture", "Street Furniture", "d_Prefab Icon", defaultExpanded: false, TabCity);
            var furnitureList = new CityGeneratorStreetDecorationList("Street Furniture", hasPlacement: true, RefreshDynamicUi);
            furnitureList.Bind(FindProperty("props.furniture"));
            streetFurnitureCard.ContentContainer.Add(furnitureList);
            RegisterCardPathAlias("props.furniture", streetFurnitureCard, TabCity);

            streetSpansCard = AddCard(parent, "streetSpans", "Street Spans", "d_Prefab Icon", defaultExpanded: false, TabCity);
            var spanList = new CityGeneratorStreetDecorationList("Street Span", hasPlacement: false, RefreshDynamicUi);
            spanList.Bind(FindProperty("props.spans"));
            streetSpansCard.ContentContainer.Add(spanList);
            RegisterCardPathAlias("props.spans", streetSpansCard, TabCity);
        }

        // An optional list of prefabs inside a card, under its own caption.
        private void AddPrefabGrid(VisualElement parent, string relativePath, string label)
        {
            SerializedProperty property = FindProperty(relativePath);
            var caption = new Label(label) { tooltip = property.tooltip };
            caption.AddToClassList("cg-field-row");
            parent.Add(caption);
            var grid = new CityGeneratorPrefabGrid(RefreshDynamicUi);
            grid.Bind(property);
            parent.Add(grid);
        }

        private void BuildDayNightCard(VisualElement parent)
        {
            dayNightCard = AddCard(parent, "dayNight", "Day/Night Cycle", "d_DirectionalLight Icon", defaultExpanded: false, TabCity);
            VisualElement content = dayNightCard.ContentContainer;

            content.Add(CreateField("dayNight.enabled", "Enabled"));
            content.Add(CreateField("dayNight.startHour", "Start Hour"));
            content.Add(CreateField("dayNight.speedMultiplier", "Speed Multiplier"));
            content.Add(CreateField("dayNight.lightColorOverTime", "Light Color Over Time"));
            content.Add(CreateField("dayNight.lightIntensityOverTime", "Light Intensity Over Time"));
        }

        private void BuildPlayerCard(VisualElement parent)
        {
            playerCard = AddCard(parent, "playerEnable", "Player", "d_CharacterController Icon", defaultExpanded: true, TabPlayer);
            VisualElement content = playerCard.ContentContainer;

            content.Add(CreateField("general.playerEnabled", "Enabled"));
            AddRequiredField(content, "general.playerPrefab", "Player Prefab (if Enabled)",
                () => FindProperty("general.playerEnabled").boolValue);
            AddRequiredField(content, "general.inputActions", "Input Actions (if Enabled)",
                () => FindProperty("general.playerEnabled").boolValue);
            RegisterCardPathAlias("general.playerEnabled", playerCard, TabPlayer);
            RegisterCardPathAlias("general.playerPrefab", playerCard, TabPlayer);
            RegisterCardPathAlias("general.inputActions", playerCard, TabPlayer);
        }

        private void BuildPlayerSettingsCard(VisualElement parent)
        {
            playerSettingsCard = AddCard(parent, "player", "Player Settings", "d_CharacterController Icon", defaultExpanded: true, TabPlayer);
            VisualElement content = playerSettingsCard.ContentContainer;

            content.Add(CreateField("player.walkSpeed"));
            content.Add(CreateField("player.runSpeed"));
            content.Add(CreateField("player.rotationSmoothTime"));
            content.Add(CreateField("player.gravity"));
            content.Add(CreateField("player.jumpHeight"));

            content.Add(CreateField("player.controllerHeight"));
            content.Add(CreateField("player.controllerRadius"));
            content.Add(CreateField("player.controllerCenter"));
            content.Add(CreateField("player.controllerSlopeLimit"));
            content.Add(CreateField("player.controllerStepOffset"));
            content.Add(CreateField("player.controllerSkinWidth"));
            content.Add(CreateField("player.controllerMinMoveDistance"));

            content.Add(CreateField("player.actionMapName"));
            content.Add(CreateField("player.moveActionName"));
            content.Add(CreateField("player.jumpActionName"));
            content.Add(CreateField("player.sprintActionName"));
            content.Add(CreateField("player.lookActionName"));
        }

        private void BuildCameraCard(VisualElement parent)
        {
            cameraCard = AddCard(parent, "camera", "Camera", "d_Camera Icon", defaultExpanded: false, TabPlayer);
            VisualElement content = cameraCard.ContentContainer;

            content.Add(CreateField("camera.fieldOfView"));
            content.Add(CreateField("camera.verticalOffset"));
            content.Add(CreateField("camera.horizontalOffset"));
            content.Add(CreateField("camera.distance"));
            content.Add(CreateField("camera.minDistance"));
            content.Add(CreateField("camera.sensitivity"));
            content.Add(CreateField("camera.minPitch"));
            content.Add(CreateField("camera.maxPitch"));
            content.Add(CreateField("camera.followSmoothTime"));
            content.Add(CreateField("camera.collisionMask"));
            content.Add(CreateField("camera.collisionRadius"));
            content.Add(CreateField("camera.lockCursor"));
        }

        private void BuildFreeCameraCard(VisualElement parent)
        {
            freeCameraCard = AddCard(parent, "freeCamera", "Free Camera", "d_SceneViewCamera", defaultExpanded: false, TabPlayer);
            VisualElement content = freeCameraCard.ContentContainer;

            content.Add(CreateField("freeCamera.enabled", "Enabled"));
            content.Add(CreateField("freeCamera.moveSpeed"));
            content.Add(CreateField("freeCamera.sprintMultiplier"));
            content.Add(CreateField("freeCamera.rotationSmoothTime"));
        }

        private void BuildPedestrianBehaviourCard(VisualElement parent)
        {
            pedestrianBehaviourCard = AddCard(parent, "pedestrianBehaviour", "Behaviour", "d_AnimatorController Icon", defaultExpanded: false, TabPedestrians);
            VisualElement content = pedestrianBehaviourCard.ContentContainer;

            content.Add(CreateField("pedestrianBehaviour.walkReferenceSpeed"));
            content.Add(CreateField("pedestrianBehaviour.runReferenceSpeed"));
            referenceSpeedMismatchWarning = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            referenceSpeedMismatchWarning.style.display = DisplayStyle.None;
            content.Add(referenceSpeedMismatchWarning);

            content.Add(CreateField("pedestrianBehaviour.paceFraction"));
            content.Add(CreateField("pedestrianBehaviour.runnerChance"));
            content.Add(CreateField("pedestrianBehaviour.speedJitter"));
            content.Add(CreateField("pedestrianBehaviour.lateralJitter"));
            content.Add(CreateField("pedestrianBehaviour.rotationSpeed"));
            content.Add(CreateField("pedestrianBehaviour.arriveRadius"));

            content.Add(CreateField("pedestrianBehaviour.idleStopChance"));
            content.Add(CreateField("pedestrianBehaviour.idleStopDurationMin"));
            content.Add(CreateField("pedestrianBehaviour.idleStopDurationMax"));
        }

        private void BuildCrowdCard(VisualElement parent)
        {
            crowdCard = AddCard(parent, "crowd", "Crowd", "d_NavMeshAgent Icon", defaultExpanded: false, TabPedestrians);
            VisualElement content = crowdCard.ContentContainer;

            content.Add(CreateField("crowd.separationCellSize"));
            content.Add(CreateField("crowd.separationRadius"));
            content.Add(CreateField("crowd.separationStrength"));
            content.Add(CreateField("crowd.playerAvoidanceRadius"));
            content.Add(CreateField("crowd.playerAvoidanceStrength"));
            content.Add(CreateField("crowd.staggerMinAgentCount"));
            content.Add(CreateField("crowd.staggerDistance"));
            content.Add(CreateField("crowd.staggerFrames"));
        }

        private void BuildCustomPlacesCard(VisualElement parent)
        {
            customPlacesCard = AddCard(parent, "customPlaces", "Custom Places", "d_Prefab On Icon", defaultExpanded: true, TabCity);
            customPlaceList = new CityGeneratorCustomPlaceList(RefreshDynamicUi);
            customPlaceList.Bind(FindProperty("customPlaces"));
            customPlacesCard.ContentContainer.Add(customPlaceList);
        }

        private void BuildMinimapCard(VisualElement parent)
        {
            minimapCard = AddCard(parent, "minimap", "Minimap", "d_GridLayoutGroup Icon", defaultExpanded: true, TabMinimap);
            VisualElement content = minimapCard.ContentContainer;

            content.Add(CreateField("minimap.enabled", "Enabled"));
            content.Add(CreateField("minimap.textureResolution", "Texture Resolution"));
            minimapResolutionWarning = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            minimapResolutionWarning.style.display = DisplayStyle.None;
            content.Add(minimapResolutionWarning);

            content.Add(CreateField("minimap.viewRadiusMeters", "View Radius (m)"));
            minimapViewRadiusWarning = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            minimapViewRadiusWarning.style.display = DisplayStyle.None;
            content.Add(minimapViewRadiusWarning);
        }

        private void BuildAmbienceCard(VisualElement parent)
        {
            ambienceCard = AddCard(parent, "audio.ambience", "Ambience", "d_AudioSource Icon", defaultExpanded: true, TabAudio);
            VisualElement content = ambienceCard.ContentContainer;

            content.Add(CreateField("audio.ambience.enabled", "Enabled"));
            var list = new CityGeneratorAmbienceClipList(RefreshDynamicUi);
            list.Bind(FindProperty("audio.ambience.clips"));
            content.Add(list);

            RegisterCardPathAlias("audio.ambience.clips", ambienceCard, TabAudio);
        }

        private void BuildPlazaAudioCard(VisualElement parent)
        {
            plazaAudioCard = AddCard(parent, "audio.plazaAudio", "Plazas", "d_AudioSource Icon", defaultExpanded: true, TabAudio);
            VisualElement content = plazaAudioCard.ContentContainer;

            content.Add(CreateField("audio.plazaAudio.enabled", "Enabled"));
            var list = new CityGeneratorPlazaAudioClipList(RefreshDynamicUi);
            list.Bind(FindProperty("audio.plazaAudio.clips"));
            content.Add(list);

            RegisterCardPathAlias("audio.plazaAudio.clips", plazaAudioCard, TabAudio);
        }

        private void BuildFooter()
        {
            validationPanel = rootVisualElement.Q<VisualElement>("cg-validation-panel");
            resultPanel = rootVisualElement.Q<VisualElement>("cg-result-panel");
            resultPanel.style.display = DisplayStyle.None;
            summaryLine = rootVisualElement.Q<Label>("cg-summary-line");

            buildNewSceneButton = rootVisualElement.Q<Button>("cg-build-new-scene-button");
            buildNewSceneButton.tooltip = BuildNewSceneButtonTooltip;
            buildNewSceneButton.clicked += BuildCityInNewScene;

            rebuildCurrentSceneButton = rootVisualElement.Q<Button>("cg-rebuild-current-scene-button");
            rebuildCurrentSceneButton.tooltip = RebuildCurrentSceneButtonTooltip;
            rebuildCurrentSceneButton.clicked += RebuildCityInCurrentScene;

            var resetButton = rootVisualElement.Q<Button>("cg-reset-defaults-button");
            resetButton.tooltip = "Discard every change and restore the tool's shipped default settings.";
            resetButton.clicked += ResetToDefaults;
        }

        private CityGeneratorCard AddCard(VisualElement parent, string settingsSegment, string title, string iconName, bool defaultExpanded, string tabId, bool isBeta = false, Color? iconColor = null)
        {
            var card = new CityGeneratorCard(settingsSegment, title, iconName, defaultExpanded, isBeta, iconColor);
            parent.Add(card);
            cardsBySettingsSegment[settingsSegment] = card;
            tabIdBySettingsSegment[settingsSegment] = tabId;
            return card;
        }

        /// <summary>
        /// Points an exact settings path at a card/tab other than the one its own top-level
        /// segment would resolve to — used for fields that were relocated to a different card
        /// (e.g. <c>general.playerPrefab</c>/<c>general.inputActions</c> now live in the Player
        /// card even though they're still serialized under <c>GeneralSettings</c>). Consulted by
        /// <see cref="RefreshValidation"/> before falling back to the segment-based lookup.
        /// </summary>
        private void RegisterCardPathAlias(string exactPath, CityGeneratorCard card, string tabId)
        {
            cardsByExactPath[exactPath] = card;
            tabIdByExactPath[exactPath] = tabId;
        }

        private PropertyField CreateField(string relativePath, string label = null)
        {
            SerializedProperty property = FindProperty(relativePath);
            var field = new PropertyField(property, label);
            field.AddToClassList("cg-field-row");
            return field;
        }

        private VisualElement CreateIntSlider(SerializedProperty property, string label, int min, int max)
        {
            var slider = new SliderInt(label, min, max) { value = property.intValue, showInputField = true, tooltip = property.tooltip };
            slider.AddToClassList("cg-field-row");
            slider.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue == property.intValue)
                    return;
                property.serializedObject.Update();
                property.intValue = evt.newValue;
                property.serializedObject.ApplyModifiedProperties();
            });
            return slider;
        }

        /// <summary>
        /// Draws <paramref name="relativePath"/>'s field with a "required" marker (see the
        /// <c>cg-required</c>/<c>cg-required--missing</c> USS classes) that only shows while
        /// <paramref name="isRequired"/> holds — e.g. the Lawn Prefab only while a plaza block is selected —
        /// mirroring the old IMGUI window's conditional red asterisk. Registered in
        /// <see cref="requiredRows"/> so <see cref="RefreshDynamicUi"/> can re-evaluate it live.
        /// </summary>
        private PropertyField AddRequiredField(VisualElement parent, string relativePath, string label, Func<bool> isRequired)
        {
            SerializedProperty property = FindProperty(relativePath);
            PropertyField field = CreateField(relativePath, label);
            parent.Add(field);
            requiredRows.Add(new RequiredRow(field, isRequired, () => property.objectReferenceValue == null));
            return field;
        }

        private bool IsLeftTrafficLightSide()
        {
            return FindProperty("props.trafficLightSide").enumValueIndex == (int)TrafficLightSide.Left;
        }

        private SerializedProperty FindProperty(string relativePath)
        {
            return serializedWindow.FindProperty("settings." + relativePath);
        }

        /// <summary>
        /// Re-derives everything that depends on the current settings values: card badges, the
        /// grid preview/summary, the three density HelpBoxes, required-field highlighting, and
        /// the live validation panel (which also enables/disables the Build button). Called after
        /// every settings change via <c>TrackSerializedObjectValue</c>, plus once right after
        /// building the UI.
        /// </summary>
        private void RefreshDynamicUi()
        {
            if (serializedWindow == null)
                return;

            bool useCustomGrid = FindProperty("general.useCustomGrid").boolValue;
            int gridWidth = FindProperty("general.gridWidth").intValue;
            int gridHeight = FindProperty("general.gridHeight").intValue;
            int plazaCount = FindProperty("general.plazaCells").arraySize;
            int customBlockCount = FindProperty("general.customBlockCells").arraySize;
            int blockCount = useCustomGrid ? customBlockCount : gridWidth * gridHeight;
            int buildingsPerBlock = FindProperty("general.buildingsPerBlock").intValue;
            int vehicleCount = FindProperty("general.vehicleCount").intValue;
            int pedestrianCount = FindProperty("general.pedestrianCount").intValue;

            generalCard.SetBadge(useCustomGrid ? $"{customBlockCount} blocks (custom)" : $"{gridWidth} x {gridHeight}");
            buildingsCard.SetBadge($"{FindProperty("buildingPrefabs").arraySize} prefabs");
            streetFurnitureCard.SetBadge($"{FindProperty("props.furniture").arraySize} entries");
            streetSpansCard.SetBadge($"{FindProperty("props.spans").arraySize} entries");
            vegetationCard.SetBadge($"{FindProperty("vegetation.prefabs").arraySize} prefabs");
            trafficCard.SetBadge(FindProperty("general.includeTraffic").boolValue ? $"{vehicleCount} vehicles" : "Disabled");
            physicsCard.SetBadge(FindProperty("general.enablePhysics").boolValue ? "Enabled" : "Disabled");
            vehiclesCard.SetBadge($"{FindProperty("vehicles").arraySize} entries");
            pedestriansCard.SetBadge($"{FindProperty("pedestrians").arraySize} entries");

            playerCard.SetBadge(FindProperty("general.playerEnabled").boolValue ? "Enabled" : "Disabled");

            float walkSpeed = FindProperty("player.walkSpeed").floatValue;
            float runSpeed = FindProperty("player.runSpeed").floatValue;
            playerSettingsCard.SetBadge($"{walkSpeed:0.#} / {runSpeed:0.#} m/s");
            cameraCard.SetBadge($"FOV {FindProperty("camera.fieldOfView").floatValue:0}°");

            float paceFraction = FindProperty("pedestrianBehaviour.paceFraction").floatValue;
            pedestrianBehaviourCard.SetBadge($"{paceFraction:P0} pace");
            crowdCard.SetBadge($"{FindProperty("crowd.staggerMinAgentCount").intValue}+ staggered");

            customizeButton.text = useCustomGrid ? "Exit Customize" : "Customize";
            customSubmodeSelector.style.display = useCustomGrid ? DisplayStyle.Flex : DisplayStyle.None;
            gridSizeSliders.style.display = useCustomGrid ? DisplayStyle.None : DisplayStyle.Flex;
            defineAreaButton.SetEnabled(!customAreaSubmode);
            definePlazasButton.SetEnabled(customAreaSubmode);

            if (useCustomGrid && customAreaSubmode)
            {
                gridPreview.BindCustomArea(FindProperty("general.customBlockCells"), RefreshDynamicUi);
                gridPreviewHint.text = "Click a \"+\" to add a block adjacent to the shape, or a \"-\" to remove a block without splitting it or emptying the shape. Plazas (green), districts (their colours) and Custom Places (white squares) are shown for reference. " + CityGeneratorGridPreview.AxisHint;
            }
            else
            {
                gridPreview.Bind(FindProperty("general.plazaCells"), RefreshDynamicUi);
                gridPreview.SetShapeMask(useCustomGrid ? FindProperty("general.customBlockCells") : null);
                gridPreviewHint.text = PlazaBoardHint;
            }

            gridPreview.SetGrid(gridWidth, gridHeight);
            customPlaceList.SetGrid(gridWidth, gridHeight);
            districtList.SetGrid(gridWidth, gridHeight);
            districtList.SetShapeMask(useCustomGrid ? FindProperty("general.customBlockCells") : null);
            // Every board paints what all the others claim, so any edit repaints all of them.
            gridPreview.Refresh();
            districtList.RefreshPreviews();
            int districtCount = FindProperty("districts").arraySize;
            districtsCard.SetBadge(districtCount == 1 ? "1 district" : $"{districtCount} districts");
            customPlaceList.SetShapeMask(useCustomGrid ? FindProperty("general.customBlockCells") : null);
            customPlaceList.RefreshPreviews();
            customPlacesCard.SetBadge($"{FindProperty("customPlaces").arraySize} entries");
            customPedestrianList.RefreshPreview(settings);
            customPedestriansCard.SetBadge($"{FindProperty("customPedestrians").arraySize} entries");
            minimapCard.SetBadge(FindProperty("minimap.enabled").boolValue ? "Enabled" : "Disabled");
            ambienceCard.SetBadge(FindProperty("audio.ambience.enabled").boolValue
                ? $"{FindProperty("audio.ambience.clips").arraySize} clips"
                : "Off");
            plazaAudioCard.SetBadge(FindProperty("audio.plazaAudio.enabled").boolValue
                ? $"{FindProperty("audio.plazaAudio.clips").arraySize} clips"
                : "Off");
            dayNightCard.SetBadge(FindProperty("dayNight.enabled").boolValue
                ? $"Starts {FindProperty("dayNight.startHour").floatValue:0.#}h"
                : "Off");
            int estimatedBuildableBlocks = Mathf.Max(0, blockCount - Mathf.Min(plazaCount, blockCount));
            int estimatedBuildings = estimatedBuildableBlocks * buildingsPerBlock + EstimateDistrictOverrideDelta(buildingsPerBlock);
            float totalSize;
            float totalSizeZ;
            if (useCustomGrid)
            {
                SerializedProperty customCellsProperty = FindProperty("general.customBlockCells");
                int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
                for (int i = 0; i < customCellsProperty.arraySize; i++)
                {
                    Vector2Int cell = customCellsProperty.GetArrayElementAtIndex(i).vector2IntValue;
                    minX = Mathf.Min(minX, cell.x); maxX = Mathf.Max(maxX, cell.x);
                    minY = Mathf.Min(minY, cell.y); maxY = Mathf.Max(maxY, cell.y);
                }
                int spanX = customCellsProperty.arraySize > 0 ? maxX - minX + 1 : 0;
                int spanY = customCellsProperty.arraySize > 0 ? maxY - minY + 1 : 0;
                totalSize = spanX * CityGeneratorConstants.CellPitch;
                totalSizeZ = spanY * CityGeneratorConstants.CellPitch;
            }
            else
            {
                totalSize = gridWidth * CityGeneratorConstants.CellPitch;
                totalSizeZ = gridHeight * CityGeneratorConstants.CellPitch;
            }
            gridPreviewCaption.text = $"{blockCount} blocks ({plazaCount} plaza) · {totalSize:0}m x {totalSizeZ:0}m";
            int customPlaceCount = FindProperty("customPlaces").arraySize;
            summaryLine.text = $"~{estimatedBuildings} buildings · {vehicleCount} vehicles · {pedestrianCount} pedestrians · {customPlaceCount} custom places";

            bool useCustomSeed = FindProperty("general.useCustomSeed").boolValue;
            seedField.style.display = useCustomSeed ? DisplayStyle.Flex : DisplayStyle.None;

            bool enablePhysics = FindProperty("general.enablePhysics").boolValue;
            vehiclePhysicsFields.style.display = enablePhysics ? DisplayStyle.Flex : DisplayStyle.None;
            physicsBetaWarning.style.display = enablePhysics ? DisplayStyle.Flex : DisplayStyle.None;

            bool leftTrafficLights = IsLeftTrafficLightSide();
            rightTrafficLightField.style.display = leftTrafficLights ? DisplayStyle.None : DisplayStyle.Flex;
            leftTrafficLightField.style.display = leftTrafficLights ? DisplayStyle.Flex : DisplayStyle.None;

            SetWarning(vehicleDensityWarning, GetVehicleDensityWarning());
            SetWarning(pedestrianDensityWarning, GetPedestrianDensityWarning());
            SetWarning(isolatedBlocksWarning, GetIsolatedBlocksWarning());
            SetWarning(referenceSpeedMismatchWarning, GetReferenceSpeedMismatchWarning());
            SetWarning(minimapResolutionWarning, GetMinimapResolutionWarning());
            SetWarning(minimapViewRadiusWarning, GetMinimapViewRadiusWarning());

            foreach (RequiredRow row in requiredRows)
            {
                bool required = row.isRequired();
                bool missing = required && row.isEmpty();
                row.row.EnableInClassList("cg-required", required);
                row.row.EnableInClassList("cg-required--missing", missing);
            }

            RefreshValidation();
            RefreshSettingsBar();
        }

        /// <summary>
        /// SPEC 21: how many buildings the districts' Buildings Per Block overrides add to (or
        /// remove from) the global estimate. Counts each real, non-plaza block once, for the first
        /// district claiming it -- the same block the builder resolves it to -- and ignores blocks
        /// the validator would reject, since the estimate only has to be close.
        /// </summary>
        private int EstimateDistrictOverrideDelta(int globalBuildingsPerBlock)
        {
            if (settings.districts == null || settings.districts.Count == 0)
                return 0;

            int maxSlots = CityGeneratorConstants.MaxBuildingSlotsPerBlock;
            int global = Mathf.Clamp(globalBuildingsPerBlock, 0, maxSlots);
            var plazaCells = new HashSet<Vector2Int>(settings.general.plazaCells);
            var shapeCells = settings.general.useCustomGrid ? new HashSet<Vector2Int>(settings.general.customBlockCells) : null;
            var counted = new HashSet<Vector2Int>();
            int delta = 0;

            foreach (DistrictEntry district in settings.districts)
            {
                if (district.cells == null)
                    continue;

                int perBlock = district.overrideBuildingsPerBlock ? Mathf.Clamp(district.buildingsPerBlock, 0, maxSlots) : global;
                foreach (Vector2Int cell in district.cells)
                {
                    bool exists = shapeCells != null
                        ? shapeCells.Contains(cell)
                        : cell.x >= 0 && cell.x < settings.general.gridWidth && cell.y >= 0 && cell.y < settings.general.gridHeight;
                    if (!exists || plazaCells.Contains(cell) || !counted.Add(cell))
                        continue;
                    delta += perBlock - global;
                }
            }

            return delta;
        }

        private static void SetWarning(HelpBox helpBox, string message)
        {
            helpBox.style.display = message == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (message != null)
                helpBox.text = message;
        }

        private void RefreshValidation()
        {
            CityGeneratorValidator.ValidateDetailed(settings, out List<CityGeneratorValidationIssue> issues, customPedestrianList.CurrentPreview);

            foreach (CityGeneratorCard card in cardsBySettingsSegment.Values)
                card.SetHasError(false);
            var tabsWithErrors = new HashSet<string>();

            validationPanel.Clear();
            foreach (CityGeneratorValidationIssue issue in issues)
            {
                var label = new Label(issue.message);
                label.AddToClassList("cg-validation-panel__item");
                label.AddToClassList(issue.isWarning ? "cg-validation-panel__item--warning" : "cg-validation-panel__item--error");
                validationPanel.Add(label);

                // Exact-path aliases (e.g. general.playerPrefab -> the Player card) take priority
                // over the segment-based lookup, so a relocated field still lights up the card and
                // tab it now visually lives in, not the one its settings segment would suggest.
                if (cardsByExactPath.TryGetValue(issue.settingsPath, out CityGeneratorCard aliasedCard))
                {
                    aliasedCard.SetHasError(true);
                }
                else
                {
                    int dotIndex = issue.settingsPath.IndexOf('.');
                    string segment = dotIndex >= 0 ? issue.settingsPath.Substring(0, dotIndex) : issue.settingsPath;
                    if (cardsBySettingsSegment.TryGetValue(segment, out CityGeneratorCard card))
                        card.SetHasError(true);
                }

                if (tabIdByExactPath.TryGetValue(issue.settingsPath, out string aliasedTabId))
                {
                    tabsWithErrors.Add(aliasedTabId);
                }
                else
                {
                    int dotIndex = issue.settingsPath.IndexOf('.');
                    string segment = dotIndex >= 0 ? issue.settingsPath.Substring(0, dotIndex) : issue.settingsPath;
                    if (tabIdBySettingsSegment.TryGetValue(segment, out string tabId))
                        tabsWithErrors.Add(tabId);
                }
            }

            tabBar.SetHasError(TabCity, tabsWithErrors.Contains(TabCity));
            tabBar.SetHasError(TabPlayer, tabsWithErrors.Contains(TabPlayer));
            tabBar.SetHasError(TabTraffic, tabsWithErrors.Contains(TabTraffic));
            tabBar.SetHasError(TabPedestrians, tabsWithErrors.Contains(TabPedestrians));
            tabBar.SetHasError(TabMinimap, tabsWithErrors.Contains(TabMinimap));
            tabBar.SetHasError(TabAudio, tabsWithErrors.Contains(TabAudio));

            int blockingCount = 0;
            foreach (CityGeneratorValidationIssue issue in issues)
            {
                if (!issue.isWarning)
                    blockingCount++;
            }
            bool valid = blockingCount == 0;
            buildNewSceneButton.SetEnabled(valid);
            rebuildCurrentSceneButton.SetEnabled(valid);
            string problemSuffix = valid ? string.Empty : $" Disabled: {blockingCount} problem(s) to fix — see below.";
            buildNewSceneButton.tooltip = BuildNewSceneButtonTooltip + problemSuffix;
            rebuildCurrentSceneButton.tooltip = RebuildCurrentSceneButtonTooltip + problemSuffix;
        }

        /// <summary>
        /// Non-blocking density warning: CarAgent has no route planning or congestion avoidance,
        /// so traffic gridlocks once vehicles fill too large a fraction of the grid's spawn nodes
        /// (see <see cref="CityGeneratorConstants.VehicleDensityWarningThreshold"/>). Returns null
        /// when there's nothing to warn about.
        /// </summary>
        private string GetVehicleDensityWarning()
        {
            bool useCustomGrid = FindProperty("general.useCustomGrid").boolValue;
            int gridWidth = FindProperty("general.gridWidth").intValue;
            int gridHeight = FindProperty("general.gridHeight").intValue;
            int vehicleCount = FindProperty("general.vehicleCount").intValue;
            if (vehicleCount <= 0)
                return null;

            int validNodes = useCustomGrid
                ? TrafficNetwork.EstimateValidSpawnNodeCountCustom(ReadCustomBlockCells())
                : TrafficNetwork.EstimateValidSpawnNodeCount(gridWidth + 1, gridHeight + 1);
            if (validNodes <= 0)
                return null;

            float occupancy = (float)vehicleCount / validNodes;
            if (occupancy <= CityGeneratorConstants.VehicleDensityWarningThreshold)
                return null;

            int recommendedMax = Mathf.FloorToInt(validNodes * CityGeneratorConstants.VehicleDensityWarningThreshold);
            string gridDescription = useCustomGrid ? "this custom shape" : $"this {gridWidth}x{gridHeight} grid";
            return $"{vehicleCount} vehicles is {occupancy:P0} of this grid's {validNodes} spawn points. " +
                   $"Traffic has no route planning, so it tends to gridlock above ~{CityGeneratorConstants.VehicleDensityWarningThreshold:P0} " +
                   $"(recommended max ~{recommendedMax} for {gridDescription}).";
        }

        /// <summary>How many block edges of <paramref name="cells"/> face out of the shape: the
        /// length of its contour, in block edges, which is what the perimeter walkway follows.</summary>
        private static int CountContourEdges(List<Vector2Int> cells)
        {
            var cellSet = new HashSet<Vector2Int>(cells);
            int count = 0;
            foreach (Vector2Int cell in cellSet)
            {
                if (!cellSet.Contains(cell + new Vector2Int(1, 0))) count++;
                if (!cellSet.Contains(cell + new Vector2Int(-1, 0))) count++;
                if (!cellSet.Contains(cell + new Vector2Int(0, 1))) count++;
                if (!cellSet.Contains(cell + new Vector2Int(0, -1))) count++;
            }

            return count;
        }

        /// <summary>Reads <c>general.customBlockCells</c> into a plain list, for the Custom Grid density estimators.</summary>
        private List<Vector2Int> ReadCustomBlockCells()
        {
            SerializedProperty property = FindProperty("general.customBlockCells");
            var cells = new List<Vector2Int>(property.arraySize);
            for (int i = 0; i < property.arraySize; i++)
                cells.Add(property.GetArrayElementAtIndex(i).vector2IntValue);
            return cells;
        }

        /// <summary>
        /// Non-blocking density warning, mirroring <see cref="GetVehicleDensityWarning"/>. Pedestrians
        /// still only spawn on Ring nodes, but Ring stopped representing the block's real walkable
        /// capacity once Interior nodes exist (SPEC 10) -- so the denominator is an estimate of the
        /// network's total node count instead, mirroring <see cref="PedestrianNetwork.Build"/>'s
        /// own per-block node counts (a full-block Custom Place's exact count isn't known before
        /// generation randomly places it, so this slightly overestimates a grid with one; a
        /// non-blocking warning doesn't need to be exact).
        /// </summary>
        private string GetPedestrianDensityWarning()
        {
            bool useCustomGrid = FindProperty("general.useCustomGrid").boolValue;
            int gridWidth = FindProperty("general.gridWidth").intValue;
            int gridHeight = FindProperty("general.gridHeight").intValue;
            int pedestrianCount = FindProperty("general.pedestrianCount").intValue;
            if (pedestrianCount <= 0)
                return null;

            int totalBlocks = useCustomGrid ? FindProperty("general.customBlockCells").arraySize : gridWidth * gridHeight;
            int plazaBlockCount = FindProperty("general.plazaCells").arraySize;
            int normalBlockCount = totalBlocks - plazaBlockCount;

            int ringNodeCount = 8 * totalBlocks;
            int interiorNodeCount = 5 * normalBlockCount;

            // The perimeter walkway adds 3 Ring nodes per block-length of contour, plus a node at
            // each corner the contour turns; the corners are left out here, same tolerance for
            // approximation as the rest of this estimate.
            int contourEdgeCount = useCustomGrid
                ? CountContourEdges(ReadCustomBlockCells())
                : 2 * (gridWidth + gridHeight);
            int perimeterNodeCount = 3 * contourEdgeCount;

            int totalNodeCount = ringNodeCount + interiorNodeCount + perimeterNodeCount;
            if (totalNodeCount <= 0)
                return null;

            float occupancy = (float)pedestrianCount / totalNodeCount;
            if (occupancy <= CityGeneratorConstants.PedestrianCountWarningThreshold)
                return null;

            int recommendedMax = Mathf.FloorToInt(totalNodeCount * CityGeneratorConstants.PedestrianCountWarningThreshold);
            string gridDescription = useCustomGrid ? "this custom shape" : $"this {gridWidth}x{gridHeight} grid";
            return $"{pedestrianCount} pedestrians is {occupancy:P0} of this grid's ~{totalNodeCount} walkable spawn/route points. " +
                   $"Above ~{CityGeneratorConstants.PedestrianCountWarningThreshold:P0} the crowd starts reading as overcrowded " +
                   $"(recommended max ~{recommendedMax} for {gridDescription}).";
        }

        /// <summary>
        /// A city with no signalled intersection has no zebra crossings either (both follow the
        /// same >= 3 real arms rule), so every block's pedestrian ring ends up isolated from every
        /// other one. Asked to CityGeneratorTrafficBuilder's shared predicate rather than
        /// re-derived: this warning used to test "gridWidth > 1 &amp;&amp; gridHeight > 1" and so
        /// claimed a 1xN/Nx1 grid had no crossings, which stopped being true once SPEC 11 started
        /// signalling border T-intersections (a 1x2 grid gets 6 lights, 6 crossings and a single
        /// connected pedestrian component). It also ignored Custom Grid entirely.
        /// </summary>
        private string GetIsolatedBlocksWarning()
        {
            if (!FindProperty("general.includePedestrians").boolValue)
                return null;

            if (FindProperty("general.useCustomGrid").boolValue)
            {
                SerializedProperty customCellsProperty = FindProperty("general.customBlockCells");
                var cells = new List<Vector2Int>(customCellsProperty.arraySize);
                for (int i = 0; i < customCellsProperty.arraySize; i++)
                    cells.Add(customCellsProperty.GetArrayElementAtIndex(i).vector2IntValue);

                if (CityGeneratorTrafficBuilder.HasSignalledIntersection(cells))
                    return null;

                return "This custom shape has no signalled intersection, so it has no crossings: " +
                       "every block's pedestrians stay confined to their own sidewalk ring.";
            }

            int gridWidth = FindProperty("general.gridWidth").intValue;
            int gridHeight = FindProperty("general.gridHeight").intValue;
            if (CityGeneratorTrafficBuilder.HasSignalledIntersection(gridWidth, gridHeight))
                return null;

            return $"A {gridWidth}x{gridHeight} grid has no signalled intersection, so it has no crossings: " +
                   "every block's pedestrians stay confined to their own sidewalk ring.";
        }

        /// <summary>
        /// Non-blocking warning: Behaviour > Walk/Run Reference Speed are calibration anchors for
        /// CharacterAnimator.controller's Locomotion blend tree, and must match Player Settings >
        /// Walk/Run Speed (see CityGeneratorSettings.PedestrianBehaviourSettings) or pedestrians foot-slide.
        /// </summary>
        private string GetReferenceSpeedMismatchWarning()
        {
            float playerWalkSpeed = FindProperty("player.walkSpeed").floatValue;
            float playerRunSpeed = FindProperty("player.runSpeed").floatValue;
            float walkReferenceSpeed = FindProperty("pedestrianBehaviour.walkReferenceSpeed").floatValue;
            float runReferenceSpeed = FindProperty("pedestrianBehaviour.runReferenceSpeed").floatValue;

            if (Mathf.Approximately(playerWalkSpeed, walkReferenceSpeed) && Mathf.Approximately(playerRunSpeed, runReferenceSpeed))
                return null;

            return $"Walk/Run Reference Speed ({walkReferenceSpeed:0.##}/{runReferenceSpeed:0.##}) no longer match Player Settings > Walk/Run Speed " +
                   $"({playerWalkSpeed:0.##}/{playerRunSpeed:0.##}). CharacterAnimator.controller's Locomotion blend tree is calibrated " +
                   "against these, so pedestrians will foot-slide until they're aligned again.";
        }

        /// <summary>Mirrors <see cref="CityGeneratorValidator"/>'s minimap texture resolution warning, inline next to the field instead of only in the bottom validation panel.</summary>
        private string GetMinimapResolutionWarning()
        {
            if (!FindProperty("minimap.enabled").boolValue)
                return null;

            int textureResolution = FindProperty("minimap.textureResolution").intValue;
            const int warningThreshold = 4096;
            if (textureResolution <= warningThreshold)
                return null;

            return $"Texture Resolution {textureResolution}px is above {warningThreshold}px — a large snapshot costs noticeable texture memory and disk space for the generated PNG asset.";
        }

        /// <summary>Mirrors <see cref="CityGeneratorValidator"/>'s minimap view radius warning, inline next to the field instead of only in the bottom validation panel.</summary>
        private string GetMinimapViewRadiusWarning()
        {
            if (!FindProperty("minimap.enabled").boolValue)
                return null;

            int gridWidth = FindProperty("general.gridWidth").intValue;
            int gridHeight = FindProperty("general.gridHeight").intValue;
            float viewRadiusMeters = FindProperty("minimap.viewRadiusMeters").floatValue;

            float width = gridWidth * CityGeneratorConstants.CellPitch + 2f * CityGeneratorConstants.RoadBaseMargin;
            float depth = gridHeight * CityGeneratorConstants.CellPitch + 2f * CityGeneratorConstants.RoadBaseMargin;
            float coveredHalfExtent = Mathf.Min(width, depth) / 2f;
            if (viewRadiusMeters <= coveredHalfExtent)
                return null;

            return $"View Radius ({viewRadiusMeters:0.#}m) is larger than the snapshot's covered world size (~{coveredHalfExtent:0.#}m half-extent for this {gridWidth}x{gridHeight} grid) — the HUD could never zoom out far enough to show it.";
        }

        // SPEC 24: keeps the linked settings asset -- the reset settings simply show as Modified
        // against it until saved or reverted.
        private void ResetToDefaults()
        {
            customPedestrianList?.Dispose();
            settings = new CityGeneratorSettings();
            CityGeneratorDefaultAssets.ApplyTo(settings);
            BuildUi();
        }

        private bool ValidateOrReport()
        {
            if (CityGeneratorValidator.Validate(settings, out List<string> errors))
                return true;

            foreach (string error in errors)
                Debug.LogError("[City Generator] " + error);

            EditorUtility.DisplayDialog(
                "City Generator - Validation Errors",
                $"Found {errors.Count} error(s):\n\n{string.Join("\n", errors)}\n\nSee the Console for details.",
                "OK");
            return false;
        }

        private void BuildCityInNewScene()
        {
            if (!ValidateOrReport())
                return;

            try
            {
                (string scenePath, CityBuildSummary summary) = GenerateCity(ReportProgress);
                ShowResult(scenePath, summary, success: true);
            }
            catch (System.Exception exception)
            {
                Debug.LogError("[City Generator] Generation failed: " + exception);
                ShowResult(null, default, success: false, exception.Message);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private void RebuildCityInCurrentScene()
        {
            if (!ValidateOrReport())
                return;

            bool confirmed = EditorUtility.DisplayDialog(
                "City Generator - Re-Build City",
                "This will regenerate the city in the current scene with the current configuration. The light, volume, camera and player are left untouched. If generation fails partway through, the existing city is left intact.",
                "Confirm",
                "Cancel");
            if (!confirmed)
                return;

            // SPEC 16: with two or more cities in the scene, Re-Build destroys all of them and
            // leaves only the freshly generated one -- a more destructive outcome than the single-
            // city case the dialog above already covers, so it gets its own confirmation naming
            // what's about to be destroyed.
            var existingRoots = CityGeneratorSceneBuilder.FindAllCityRoots(
                UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene());
            if (existingRoots.Count >= 2)
            {
                string names = string.Join(", ", existingRoots.ConvertAll(root => root.name));
                bool confirmedMultiple = EditorUtility.DisplayDialog(
                    "City Generator - Re-Build City",
                    $"This scene has {existingRoots.Count} cities: {names}. Re-Build will destroy all of them and leave only the newly generated city. Continue?",
                    "Confirm",
                    "Cancel");
                if (!confirmedMultiple)
                    return;
            }

            try
            {
                CityBuildSummary summary = CityGeneratorSceneBuilder.RebuildInActiveScene(settings, ReportProgress);
                string scenePath = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene().path;
                LinkToGeneratedSceneAsset(scenePath);
                LogSummary(scenePath, summary);
                ShowResult(scenePath, summary, success: true);
            }
            catch (System.Exception exception)
            {
                Debug.LogError("[City Generator] Generation failed: " + exception);
                ShowResult(null, default, success: false, exception.Message + " The previous city has not been lost — it is still in the scene.");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private static void ReportProgress(string phase, float fraction)
        {
            EditorUtility.DisplayProgressBar("City Generator", phase, fraction);
        }

        private void ShowResult(string scenePath, CityBuildSummary summary, bool success, string errorMessage = null)
        {
            resultPanel.Clear();
            resultPanel.style.display = DisplayStyle.Flex;
            resultPanel.EnableInClassList("cg-result-panel--success", success);

            var title = new Label(success ? "City generated" : "Generation failed");
            title.AddToClassList("cg-result-panel__title");
            resultPanel.Add(title);

            if (!success)
            {
                var errorLabel = new Label(errorMessage + " (see the Console for details)");
                errorLabel.AddToClassList("cg-result-panel__stats");
                resultPanel.Add(errorLabel);
                return;
            }

            int propsTotal = summary.lampCount + summary.binCount + summary.furnitureCount + summary.spanCount;
            int vegetationTotal = summary.plazaSolidCount + summary.streetTreeCount;
            var stats = new Label(
                $"{scenePath}\n{summary.blockCount} blocks · {summary.buildingCount} buildings · " +
                $"{propsTotal} props · {vegetationTotal} vegetation · {summary.trafficLightCount} traffic lights · " +
                $"{summary.vehicleCount} vehicles · {summary.pedestrianCount} pedestrians");
            stats.AddToClassList("cg-result-panel__stats");
            resultPanel.Add(stats);

            if (!string.IsNullOrEmpty(scenePath))
            {
                var pingButton = new Button(() => EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath)))
                    { text = "Ping Scene", tooltip = "Highlight the generated scene asset in the Project window." };
                resultPanel.Add(pingButton);
            }
        }

        /// <summary>Validated settings -> generated, saved scene. No dialogs: kept separate from <see cref="BuildCityInNewScene"/> so it can be exercised directly (e.g. from tests) without a modal blocking the Editor.</summary>
        internal (string scenePath, CityBuildSummary summary) GenerateCity(Action<string, float> onProgress = null)
        {
            (string scenePath, CityBuildSummary summary) = CityGeneratorSceneBuilder.BuildAndSaveScene(settings, onProgress);
            LinkToGeneratedSceneAsset(scenePath);
            LogSummary(scenePath, summary);
            return (scenePath, summary);
        }

        private static void LogSummary(string scenePath, CityBuildSummary summary)
        {
            int propsTotal = summary.lampCount + summary.binCount + summary.furnitureCount + summary.spanCount;
            int vegetationTotal = summary.plazaSolidCount + summary.streetTreeCount;

            Debug.Log(
                $"[City Generator] Built '{scenePath}': {summary.blockCount} blocks, {summary.buildingCount} buildings, " +
                $"{propsTotal} props (lamps {summary.lampCount}, bins {summary.binCount}, furniture {summary.furnitureCount}, spans {summary.spanCount}), " +
                $"{vegetationTotal} vegetation instances, {summary.trafficLightCount} traffic lights, " +
                $"{summary.vehicleCount} vehicles, {summary.pedestrianCount} pedestrians.");
        }
    }
}
