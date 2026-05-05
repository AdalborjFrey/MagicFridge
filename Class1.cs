using BepInEx;
using GameNetcodeStuff;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using UnityEngine;

// Interactive Terminal API (v1.3.0+)
using InteractiveTerminalAPI.UI;
using InteractiveTerminalAPI.UI.Application;
using InteractiveTerminalAPI.UI.Cursor;
using InteractiveTerminalAPI.UI.Screen;

namespace InfiniteFridgeMod
{
    // ═══════════════════════════════════════════════════════════════════════
    // 1. ENTRY POINT & DEPENDENCY
    // ═══════════════════════════════════════════════════════════════════════
    [BepInPlugin("com.tuusuario.infinitefridge", "Infinite Fridge Interactive", "1.1.0")]
    [BepInDependency("WhiteSpike.InteractiveTerminalAPI", BepInDependency.DependencyFlags.HardDependency)]
    public class InfiniteFridgePlugin : BaseUnityPlugin
    {
        private readonly Harmony harmony = new Harmony("com.tuusuario.infinitefridge");

        void Awake()
        {
            harmony.PatchAll();

            // Registramos la aplicación en la API de WhiteSpike
            InteractiveTerminalManager.RegisterApplication<FridgeExtractionApp>(
                new string[] { "sacar", "fridge" },
                caseSensitive: false
            );

            Logger.LogInfo("Infinite Fridge con Interactive Terminal API 1.3.0+ cargado correctamente.");
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // 2. DATA MODEL
    // ═══════════════════════════════════════════════════════════════════════
    public class StoredItem { public Item itemPrefab; public int scrapValue; }

    public static class FridgeStorage
    {
        public static List<StoredItem> items = new List<StoredItem>();
        private static PlaceableShipObject _cachedFridge;

        public static PlaceableShipObject GetFridge()
        {
            if (_cachedFridge != null) return _cachedFridge;
            if (StartOfRound.Instance == null) return null;

            _cachedFridge = UnityEngine.Object.FindObjectsOfType<PlaceableShipObject>()
                .FirstOrDefault(p =>
                    p.unlockableID >= 0 &&
                    p.unlockableID < StartOfRound.Instance.unlockablesList.unlockables.Count &&
                    StartOfRound.Instance.unlockablesList.unlockables[p.unlockableID]
                        .unlockableName.ToLower().Contains("fridge"));
            return _cachedFridge;
        }

        public static bool IsFridgeSurface(PlaceableObjectsSurface surface)
        {
            if (surface == null || StartOfRound.Instance == null) return false;
            PlaceableShipObject parent = surface.GetComponentInParent<PlaceableShipObject>();
            if (parent == null || parent.unlockableID < 0) return false;
            if (parent.unlockableID >= StartOfRound.Instance.unlockablesList.unlockables.Count) return false;
            return StartOfRound.Instance.unlockablesList.unlockables[parent.unlockableID]
                .unlockableName.ToLower().Contains("fridge");
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // 3. UI CON INTERACTIVE TERMINAL API 1.3.0
    // ═══════════════════════════════════════════════════════════════════════

    // El tipo genérico es estricto en la versión 1.3.0
    public class FridgeExtractionApp : CounterPageApplication<CursorCounterElement>
    {
        // Usamos una lista auxiliar para evitar tener que leer nombres del UI y evitar fallos
        private List<string> orderedItemNames = new List<string>();

        public override void Initialization()
        {
            orderedItemNames.Clear();
            var groupedItems = FridgeStorage.items
                .GroupBy(i => i.itemPrefab.itemName)
                .ToList();

            List<CursorCounterElement> cursorElements = new List<CursorCounterElement>();

            foreach (var group in groupedItems)
            {
                int totalAvailable = group.Count();
                int unitValue = group.First().scrapValue;
                string itemName = group.Key;
                orderedItemNames.Add(itemName);

                // Argumentos posicionales estándar: Texto, Límite máximo, Acción individual
                CursorCounterElement element = new CursorCounterElement(
                    $"{itemName.PadRight(18)} Disp: {totalAvailable} | ${unitValue} c/u",
                    totalAvailable,
                    null
                );

                cursorElements.Add(element);
            }

            // Uso de CursorMenu genérico como requiere la v1.3.0
            CursorMenu<CursorCounterElement> inventoryMenu = new CursorMenu<CursorCounterElement>(
                cursorElements.ToArray(),
                "=== REFRIGERADOR INFINITO ===\n[W/S] Navegar | [A/D] Seleccionar Cantidad\n[ENTER] Confirmar | [ESC] Salir\n\n"
            );

            // BoxedScreen mediante argumentos posicionales (Título, Menú)
            IScreen inventoryScreen = new BoxedScreen(
                "Refrigerador",
                inventoryMenu
            );

            this.currentScreen = inventoryScreen;
            inventoryMenu.OnConfirm += ExecuteExtraction;
        }

        private void ExecuteExtraction()
        {
            CursorMenu<CursorCounterElement> menu = (CursorMenu<CursorCounterElement>)this.currentScreen.menu;
            int totalExtracted = 0;
            int totalValue = 0;
            Terminal terminalInstance = UnityEngine.Object.FindObjectOfType<Terminal>();

            if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer && terminalInstance != null)
            {
                for (int i = 0; i < menu.elements.Length; i++)
                {
                    CursorCounterElement element = menu.elements[i];

                    // La propiedad en 1.3.0 es PascalCase
                    int amountToExtract = element.CurrentCounter;

                    if (amountToExtract > 0)
                    {
                        string targetItemName = orderedItemNames[i];

                        var itemsToSpawn = FridgeStorage.items
                            .Where(item => item.itemPrefab.itemName == targetItemName)
                            .Take(amountToExtract)
                            .ToList();

                        foreach (var storedItem in itemsToSpawn)
                        {
                            Vector3 spawnPos = terminalInstance.transform.position + (terminalInstance.transform.forward * (1.5f + (totalExtracted * 0.2f)));
                            GameObject obj = UnityEngine.Object.Instantiate(storedItem.itemPrefab.spawnPrefab, spawnPos, Quaternion.identity);

                            GrabbableObject grabbable = obj.GetComponent<GrabbableObject>();
                            if (grabbable != null)
                            {
                                grabbable.fallTime = 0f;
                                grabbable.SetScrapValue(storedItem.scrapValue);
                            }

                            obj.GetComponent<NetworkObject>()?.Spawn();
                            FridgeStorage.items.Remove(storedItem);

                            totalExtracted++;
                            totalValue += storedItem.scrapValue;
                        }
                    }
                }
            }

            // --- Pantallas de Confirmación/Error ---
            if (totalExtracted > 0)
            {
                CursorMenu<CursorElement> successMenu = new CursorMenu<CursorElement>(
                    new CursorElement[] {
                        // Argumentos posicionales: Texto a mostrar y Método a ejecutar
                        new CursorElement("Volver", () => this.Initialization())
                    }
                );

                IScreen successScreen = new BoxedScreen(
                    "EXTRACCION EXITOSA",
                    successMenu,
                    $"\nHas extraido {totalExtracted} items.\nValor total: ${totalValue}.\n\n"
                );

                SwitchScreen(successScreen);
            }
            else
            {
                CursorMenu<CursorElement> errorMenu = new CursorMenu<CursorElement>(
                    new CursorElement[] {
                        new CursorElement("Volver", () => this.Initialization())
                    }
                );

                IScreen errorScreen = new BoxedScreen(
                    "ERROR",
                    errorMenu,
                    "\nNo seleccionaste ninguna cantidad o no eres el Host.\n\n"
                );

                SwitchScreen(errorScreen);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // 4. PARCHES DE FÍSICA PARA ALMACENAR (SIN CAMBIOS)
    // ═══════════════════════════════════════════════════════════════════════
    [HarmonyPatch(typeof(Terminal), "RotateShipDecorSelection")]
    public class FridgeAlwaysInStorePatch
    {
        [HarmonyPostfix]
        public static void Postfix(Terminal __instance)
        {
            if (StartOfRound.Instance == null) return;
            UnlockableItem fridge = StartOfRound.Instance.unlockablesList.unlockables
                .FirstOrDefault(u => u.unlockableName.ToLower().Contains("fridge"));

            if (fridge != null && fridge.shopSelectionNode != null &&
                !__instance.ShipDecorSelection.Contains(fridge.shopSelectionNode))
                __instance.ShipDecorSelection.Add(fridge.shopSelectionNode);
        }
    }

    [HarmonyPatch(typeof(PlayerControllerB), "DiscardHeldObject")]
    public class StoreItemInFridgePatch
    {
        private static GrabbableObject _pendingStore = null;

        [HarmonyPrefix]
        public static void Prefix(PlayerControllerB __instance)
        {
            _pendingStore = null;
            if (!__instance.IsOwner || __instance.currentlyHeldObjectServer == null) return;
            if (FridgeShelfPlacementPatch.IsHandlingShelfDrop) return;

            PlaceableShipObject fridge = FridgeStorage.GetFridge();
            if (fridge == null) return;

            if (Vector3.Distance(__instance.transform.position, fridge.transform.position) < 3.0f)
                _pendingStore = __instance.currentlyHeldObjectServer;
        }

        [HarmonyPostfix]
        public static void Postfix()
        {
            if (_pendingStore == null) return;
            GrabbableObject obj = _pendingStore;
            _pendingStore = null;

            FridgeStorage.items.Add(new StoredItem { itemPrefab = obj.itemProperties, scrapValue = obj.scrapValue });

            NetworkObject netObj = obj.GetComponent<NetworkObject>();
            if (netObj != null && netObj.IsSpawned && NetworkManager.Singleton?.IsServer == true)
                netObj.Despawn();
            else if (obj != null)
                UnityEngine.Object.Destroy(obj.gameObject);

            HUDManager.Instance?.DisplayTip("Refrigerador", "Objeto almacenado.");
        }
    }

    [HarmonyPatch(typeof(PlaceableObjectsSurface), "PlaceObject")]
    public class FridgeShelfPlacementPatch
    {
        public static bool IsHandlingShelfDrop = false;

        [HarmonyPrefix]
        public static bool Prefix(PlaceableObjectsSurface __instance, GrabbableObject gObject)
        {
            if (!FridgeStorage.IsFridgeSurface(__instance)) return true;
            if (gObject == null) return false;

            IsHandlingShelfDrop = true;
            FridgeStorage.items.Add(new StoredItem { itemPrefab = gObject.itemProperties, scrapValue = gObject.scrapValue });

            PlayerControllerB[] players = UnityEngine.Object.FindObjectsOfType<PlayerControllerB>();
            foreach (PlayerControllerB player in players)
            {
                if (player.currentlyHeldObjectServer == gObject)
                {
                    player.DiscardHeldObject();
                    break;
                }
            }
            IsHandlingShelfDrop = false;

            NetworkObject netObj = gObject.GetComponent<NetworkObject>();
            if (netObj != null && netObj.IsSpawned && NetworkManager.Singleton?.IsServer == true)
                netObj.Despawn();
            else if (gObject != null)
                UnityEngine.Object.Destroy(gObject.gameObject);

            HUDManager.Instance?.DisplayTip("Refrigerador", "Objeto almacenado.");
            return false;
        }
    }
}