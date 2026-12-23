using System.Collections.Generic;
using System.Linq;
using CityGenerator.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace CityGenerator.Tests.EditMode.Generation
{
    /// <summary>
    /// SPEC 25: variants, plaza vegetation, street furniture and street spans. The first test pins
    /// the promise the rest of the tool relies on: using them never moves what was already there.
    /// </summary>
    internal class StreetFurnitureTests
    {
        private const string Folder = "Assets/__StreetFurnitureTests";
        private readonly List<GameObject> spawned = new();

        [OneTimeSetUp]
        public void CreateFolder() => AssetDatabase.CreateFolder("Assets", "__StreetFurnitureTests");

        [OneTimeTearDown]
        public void DeleteFolder() => AssetDatabase.DeleteAsset(Folder);

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject root in spawned)
            {
                if (root != null)
                    Object.DestroyImmediate(root);
            }
            spawned.Clear();
        }

        private static CityGeneratorSettings MakeSettings(int size = 4)
        {
            var settings = new CityGeneratorSettings();
            CityGeneratorDefaultAssets.ApplyTo(settings);
            settings.general.gridWidth = size;
            settings.general.gridHeight = size;
            settings.general.useCustomSeed = true;
            settings.general.seed = 23;
            settings.general.plazaCells = new List<Vector2Int> { new(1, 1), new(2, 2) };
            settings.general.vehicleCount = 6;
            settings.general.pedestrianCount = 6;
            settings.customPlaces.Clear();
            settings.customPedestrians.Clear();
            settings.districts.Clear();
            settings.minimap.enabled = false;
            return settings;
        }

        private Transform Generate(CityGeneratorSettings settings)
        {
            var root = new GameObject("StreetFurnitureCity");
            spawned.Add(root);
            CityGeneratorContentAssembler.Assemble(settings, root.transform);
            return root.transform;
        }

        // A box prefab, optionally with colliders standing for posts at both sides of the street.
        private static GameObject MakePrefab(string name, Vector3 center, Vector3 size, bool posts = false)
        {
            GameObject source = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(source.GetComponent<Collider>());
            var root = new GameObject(name);
            source.transform.SetParent(root.transform);
            source.transform.localPosition = center;
            source.transform.localScale = size;
            if (posts)
            {
                foreach (float x in new[] { -5.9f, 5.9f })
                {
                    var post = root.AddComponent<BoxCollider>();
                    post.center = new Vector3(x, 3f, 0f);
                    post.size = new Vector3(0.3f, 6f, 0.3f);
                }
            }
            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, $"{Folder}/{name}.prefab");
            Object.DestroyImmediate(root);
            return prefab;
        }

        private static List<string> Describe(Transform root, params string[] groups)
        {
            var lines = new List<string>();
            foreach (string group in groups)
            {
                foreach (Transform item in root.Find(group).GetComponentsInChildren<Transform>(true))
                {
                    GameObject source = PrefabUtility.GetCorrespondingObjectFromSource(item.gameObject);
                    lines.Add($"{group}/{item.name}/{(source != null ? source.name : "-")}/{item.position}/{item.rotation.eulerAngles}");
                }
            }
            return lines;
        }

        private static readonly string[] ExistingGroups = { "Buildings", "Plaza", "Trees", "StreetLights", "Props", "TrafficLights", "Vehicles" };

        [Test]
        public void FurnitureAndSpans_LeaveTheRestOfTheCityUntouched()
        {
            Transform plain = Generate(MakeSettings());
            CityGeneratorSettings decorated = MakeSettings();
            decorated.props.furniture.Add(new StreetFurnitureEntry { prefab = MakePrefab("Box", Vector3.up * 0.5f, Vector3.one), density = 0.3f });
            decorated.props.spans.Add(new StreetSpanEntry { prefab = MakePrefab("Cable", Vector3.up * 6f, new Vector3(12f, 0.1f, 0.1f), posts: true), density = 0.5f });
            Transform withDecoration = Generate(decorated);

            Assert.Greater(withDecoration.Find("StreetFurniture").childCount, 0);
            Assert.Greater(withDecoration.Find("StreetSpans").childCount, 0);
            Assert.AreEqual(0, plain.Find("StreetFurniture").childCount);
            Assert.AreEqual(0, plain.Find("StreetSpans").childCount);
            CollectionAssert.AreEqual(Describe(plain, ExistingGroups), Describe(withDecoration, ExistingGroups));
        }

        [Test]
        public void SameSeed_GivesTheSameDecoration()
        {
            GameObject box = MakePrefab("SeedBox", Vector3.up * 0.5f, Vector3.one);
            GameObject bin = MakePrefab("SeedBin", Vector3.up * 0.5f, Vector3.one * 0.5f);
            CityGeneratorSettings Settings()
            {
                CityGeneratorSettings settings = MakeSettings();
                settings.props.furniture.Add(new StreetFurnitureEntry { prefab = box, density = 0.2f });
                settings.props.binVariants.Add(bin);
                return settings;
            }

            CollectionAssert.AreEqual(
                Describe(Generate(Settings()), "StreetFurniture", "Props"),
                Describe(Generate(Settings()), "StreetFurniture", "Props"));
        }

        [Test]
        public void Furniture_KeepsToItsDistrict_AndDoesNotOverlap()
        {
            CityGeneratorSettings settings = MakeSettings();
            settings.districts.Add(new DistrictEntry { name = "Old Town", cells = new List<Vector2Int> { new(0, 0), new(0, 1) }, buildingPrefabs = new List<GameObject>(settings.buildingPrefabs) });
            settings.props.furniture.Add(new StreetFurnitureEntry { prefab = MakePrefab("DistrictBox", Vector3.up * 0.5f, Vector3.one), density = 0.5f, districts = new List<string> { " old town " } });
            Transform root = Generate(settings);

            Transform furniture = root.Find("StreetFurniture");
            Assert.Greater(furniture.childCount, 0);
            float half = CityGeneratorConstants.BlockSize / 2f;
            Vector3[] centers = { CityGeneratorGrid.GetBlockCenter(0, 0, 4, 4), CityGeneratorGrid.GetBlockCenter(0, 1, 4, 4) };
            var obstacles = new[] { "Buildings", "StreetLights", "Props", "Trees" }
                .SelectMany(group => root.Find(group).GetComponentsInChildren<Renderer>()).Select(renderer => renderer.bounds).ToList();
            foreach (Transform item in furniture)
            {
                Assert.IsTrue(centers.Any(center => Mathf.Abs(item.position.x - center.x) <= half && Mathf.Abs(item.position.z - center.z) <= half), $"{item.name} is outside its district.");
                Bounds bounds = CityGeneratorBoundsUtility.GetWorldBounds(item.gameObject);
                bounds.Expand(-0.02f);
                Assert.IsFalse(obstacles.Any(other => other.min.x < bounds.max.x && other.max.x > bounds.min.x && other.min.z < bounds.max.z && other.max.z > bounds.min.z), $"{item.name} overlaps something.");
            }
        }

        [Test]
        public void PlazaFurniture_StandsInsidePlazas()
        {
            CityGeneratorSettings settings = MakeSettings();
            settings.props.furniture.Add(new StreetFurnitureEntry { prefab = MakePrefab("PlazaBox", Vector3.up * 0.5f, Vector3.one), placement = StreetFurniturePlacement.Plaza, density = 0.4f });
            Transform furniture = Generate(settings).Find("StreetFurniture");

            Assert.Greater(furniture.childCount, 0);
            Vector3[] plazas = { CityGeneratorGrid.GetBlockCenter(1, 1, 4, 4), CityGeneratorGrid.GetBlockCenter(2, 2, 4, 4) };
            foreach (Transform item in furniture)
                Assert.IsTrue(plazas.Any(center => Mathf.Abs(item.position.x - center.x) <= 21f && Mathf.Abs(item.position.z - center.z) <= 21f), $"{item.name} is outside the plazas.");
        }

        [Test]
        public void Furniture_KeepsClearOfTheSidesOfACornerCustomPlace()
        {
            CityGeneratorSettings settings = MakeSettings();
            settings.customPlaces.Add(new CustomPlaceEntry { title = "Station", prefab = settings.buildingPrefabs[0], occupiesFullBlock = false, blockCell = new Vector2Int(0, 0), cornerSlot = 3, positionAssigned = true });
            settings.props.furniture.Add(new StreetFurnitureEntry { prefab = MakePrefab("GateBox", Vector3.up * 0.5f, Vector3.one * 0.4f), density = 1f });
            Transform furniture = Generate(settings).Find("StreetFurniture");

            Vector3 center = CityGeneratorGrid.GetBlockCenter(0, 0, 4, 4);
            foreach (Transform item in furniture)
            {
                Vector3 local = item.position - center;
                Assert.IsFalse(local.x > 0f && local.x < 23f && local.z > 0f && local.z < 23f, $"{item.name} stands on the custom place's side.");
            }
        }

        [Test]
        public void PlazaVariants_AndOwnVegetation_AreUsed()
        {
            CityGeneratorSettings settings = MakeSettings(6);
            settings.general.plazaCells = Enumerable.Range(0, 12).Select(i => new Vector2Int(i % 6, i / 6)).ToList();
            GameObject pavilion = MakePrefab("Pavilion", Vector3.up, Vector3.one * 2f);
            GameObject palm = MakePrefab("Palm", Vector3.up, Vector3.one);
            settings.plaza.centerpieceVariants.Add(pavilion);
            settings.plaza.vegetationPrefabs.Add(palm);
            Transform root = Generate(settings);

            var centerpieces = root.Find("Plaza").GetComponentsInChildren<Transform>().Where(item => item.name == "Centerpiece")
                .Select(item => PrefabUtility.GetCorrespondingObjectFromSource(item.gameObject)).Distinct().ToList();
            CollectionAssert.AreEquivalent(new[] { settings.plaza.centerpiecePrefab, pavilion }, centerpieces);
            foreach (Transform tree in root.Find("Trees"))
                Assert.AreEqual(tree.name.StartsWith("Tree_Plaza"), PrefabUtility.GetCorrespondingObjectFromSource(tree.gameObject) == palm, tree.name);
        }

        [Test]
        public void ClearanceOverRoad_MeasuresOnlyWhatIsOverTheRoad()
        {
            GameObject cable = MakePrefab("HighCable", Vector3.up * 6f, new Vector3(12f, 0.2f, 0.2f), posts: true);
            Assert.AreEqual(5.9f + CityGeneratorConstants.GroundDatumY, CityGeneratorStreetFurnitureBuilder.ClearanceOverRoad(cable), 0.01f);
            GameObject beside = MakePrefab("Beside", new Vector3(7f, 1f, 0f), Vector3.one);
            Assert.IsTrue(float.IsPositiveInfinity(CityGeneratorStreetFurnitureBuilder.ClearanceOverRoad(beside)));
        }

        [Test]
        public void Validator_BlocksALowSpan_AndWarnsAboutAnUnknownDistrict()
        {
            CityGeneratorSettings settings = MakeSettings();
            settings.props.spans.Add(new StreetSpanEntry { prefab = MakePrefab("LowCable", Vector3.up * 4f, new Vector3(12f, 0.1f, 0.1f)), density = 0.1f });
            settings.props.furniture.Add(new StreetFurnitureEntry { prefab = MakePrefab("LostBox", Vector3.up, Vector3.one), density = 0.1f, districts = new List<string> { "Nowhere" } });

            CityGeneratorValidator.ValidateDetailed(settings, out List<CityGeneratorValidationIssue> issues);
            Assert.IsTrue(issues.Any(issue => issue.settingsPath == "props.spans" && !issue.isWarning));
            Assert.IsTrue(issues.Any(issue => issue.settingsPath == "props.furniture" && issue.isWarning));
        }

        [Test]
        public void Validator_AcceptsASpanOnPosts()
        {
            CityGeneratorSettings settings = MakeSettings();
            settings.props.spans.Add(new StreetSpanEntry { prefab = MakePrefab("GoodCable", Vector3.up * 6f, new Vector3(12f, 0.1f, 0.1f), posts: true), density = 0.1f });
            CityGeneratorValidator.ValidateDetailed(settings, out List<CityGeneratorValidationIssue> issues);
            Assert.IsFalse(issues.Any(issue => issue.settingsPath == "props.spans"));
        }
    }
}
