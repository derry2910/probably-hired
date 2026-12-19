using System;
using UnityEngine;
using WildeHumanMod.Api;
using WildeHumanMod.Config;
using WildeHumanMod.Data;
using WildeHumanMod.DebugTools;
using WildeHumanMod.Employees;
using WildeHumanMod.Items;
using WildeHumanMod.LifeSupport;
using WildeHumanMod.Operations;
using WildeHumanMod.Story;
using WildeHumanMod.Tech;
using WildeHumanMod.UI;

namespace WildeHumanMod
{
    /// <summary>
    /// 王尔德人力管理扩展 Mod 主入口（Phase 4：养殖投喂机式营养膏发放机、穿透维生网络与员工手册 UI）
    /// </summary>
    public class ModEntry : IMod
    {
        public const string ModId = "wilde_human_mod";
        public const string ModDisplayName = "劳务派遣 / PROBABLY HIRED";

        /// <summary>
        /// 编译期版本号，取自 csproj 的 Version 字段。manifest 读不到时用它兜底，
        /// 避免日志与 manifest 版本漂移（历史问题：日志硬编码 1.0.1，manifest 已是 1.0.2）。
        /// </summary>
        private static string BuildVersion
        {
            get
            {
                try
                {
                    var attr = (System.Reflection.AssemblyInformationalVersionAttribute)
                        System.Attribute.GetCustomAttribute(
                            typeof(ModEntry).Assembly,
                            typeof(System.Reflection.AssemblyInformationalVersionAttribute));
                    if (attr != null && !string.IsNullOrEmpty(attr.InformationalVersion))
                        return attr.InformationalVersion;

                    var v = typeof(ModEntry).Assembly.GetName().Version;
                    if (v != null) return v.ToString(3);
                }
                catch (Exception) { }
                return "unknown";
            }
        }

        public static ModEntry Instance { get; private set; }
        public static WildeExtensionRegistry ExtensionRegistry { get; private set; }
        public static LaborDispatchRegistry DispatchRegistry { get; private set; }
        internal static UnitDispatchHookRegistry UnitDispatchHooks { get; private set; }

        private ModManifest _manifest;
        private bool _hooksRegistered;
        private bool _configurationLoaded;
#if INCLUDE_PIMP_L2
        private readonly ProbablyPimp.ModEntry _pimp = new ProbablyPimp.ModEntry();
#endif

        public void Init(ModManifest manifest)
        {
            Instance = this;
            _manifest = manifest;

            WildeModSettings.Initialize(ModId);
            ExtensionRegistry = new WildeExtensionRegistry();
            DispatchRegistry = new LaborDispatchRegistry();
            UnitDispatchHooks = new UnitDispatchHookRegistry();
            WildeEquipmentPage.Register(DispatchRegistry);
            ModHelper.Expose(ModId, WildeExtensionRegistry.ExposedServiceKey, ExtensionRegistry);
            ModHelper.Expose(ModId, LaborDispatchRegistry.ExposedServiceKey, DispatchRegistry);
            ModHelper.Expose(ModId, UnitDispatchHookRegistry.ExposedServiceKey, UnitDispatchHooks);

            // On cold startup the loader has not added our folder to ModLoader.Mods yet.
            if (ModHelper.GetModFolder(ModId) != null) LoadConfiguration();
#if INCLUDE_PIMP_L2
            _pimp.Init(manifest);
#endif

            Debug.Log(
                $"[{ModDisplayName}] Init 完成 " +
                $"(ID={manifest?.ID ?? ModId}, Version={manifest?.ModVersion ?? BuildVersion}, BalanceVer={WildeBalanceConfig.Current.Version}, TagPoolVer={WildeTagPoolConfig.Current.Version}, Tags={DispatchRegistry.RegisteredTags.Count})。"
            );
        }

        private void LoadConfiguration()
        {
            if (_configurationLoaded) return;

            WildeBalanceConfig.LoadOrInitialize(ModId);
            WildeTagPoolConfig.LoadOrInitialize(ModId);
            WildeDimensionConfig.LoadOrInitialize(ModId);
            WildeGrowthConfig.Load(ModId);
            WildeEquipmentConfig.LoadOrInitialize(ModId);
            WildeOccupationConfig.LoadOrInitialize(ModId);
            WildePortraitAnchorConfig.LoadOptional(ModId);
            WildeTagPoolConfig.RegisterConfiguredTags(DispatchRegistry);
            WildeDimensionConfig.RegisterDimensionTags(DispatchRegistry);
            WildeEquipmentConfig.RegisterEquipmentTags(DispatchRegistry);
            _configurationLoaded = true;
            if (_hooksRegistered) WildeItemRegistry.RegisterChemistryRecipes();
        }

        private void HandleModAssetsLoaded(LoadedMod mod)
        {
            if (mod?.Manifest?.ID == ModId) LoadConfiguration();
        }

        public void OnEnable()
        {
            RegisterHooks();
            RegisterDebugTools();
            if (_configurationLoaded) WildeItemRegistry.RegisterChemistryRecipes();
            WildeStarterAndSanyeService.RegisterStartingScenario();
            WildeNativeTradePatches.Install();
            WildeEmployeeManualUI.EnsureInstalled();

            if (PlayerStore.HasInstance)
            {
                WildeStarterAndSanyeService.EnsureSanyePortraitRegistered();
                WildeTechTree.RegisterAll();
                WildeEmployeeProfileService.InitializeAllLoadedEmployees();
                WildeEmployeeContainerService.RebindAllLoadedContainers();
                WildeItemRegistry.RebindAllLoadedColorSigns();
                WildeItemRegistry.RefreshAllLoadedModItemDescriptions();
                WildeLifeSupportService.RefreshAllDispenserVisuals();
            }

            WildeSupplyAndVendorService.OnLootTablesLoaded();
            WildeModSettings.LogCurrentSettings();

            if (WildeModSettings.DebugLogEnabled)
            {
                Debug.Log(
                    $"[{ModDisplayName}] 已启用（R1 L1 纯净通用底座就绪：4组公开接口已暴露，成人/违禁内容已剥离至 L2）。"
                );
            }

#if INCLUDE_PIMP_L2
            _pimp.OnEnable();
#endif
        }

        public void OnDisable()
        {
#if INCLUDE_PIMP_L2
            try { _pimp.OnDisable(); }
            finally { DisableL1(); }
#else
            DisableL1();
#endif
        }

        private void DisableL1()
        {
            UnregisterHooks();
            WildeItemRegistry.UnregisterChemistryRecipes();
            WildeNativeTradePatches.Uninstall();
            WildeSupplyAndVendorService.ResetLootTableRegistrationFlag();
            WildeStarterAndSanyeService.UnregisterStartingScenario();
            WildeTechTree.UnregisterAll();
            WildeEmployeeManualUI.TearDown();
            ModHelper.RemoveDebugFunctions(ModId);

            if (WildeModSettings.DebugLogEnabled)
            {
                Debug.Log($"[{ModDisplayName}] 已停用并安全清理全部科技树节点、窗口与钩子。");
            }
        }

        private void RegisterHooks()
        {
            if (_hooksRegistered) return;

            ModHook.OnModAssetsLoaded += HandleModAssetsLoaded;
            ModHook.OnModItemDirectoryInit += HandleModItemDirectoryInit;
            ModHook.OnLootTablesLoaded += HandleLootTablesLoaded;
            ModHook.OnPlaceInventorInventoryItemLate += HandlePlaceInventorInventoryItemLate;
            ModHook.OnCreateTooltipLate += HandleCreateTooltipLate;
            ModHook.OnNetworkUpgradeUnlocked += HandleNetworkUpgradeUnlocked;
            ModHook.OnHandlingNightlyServicesEarly += HandleNightlyServicesEarly;
            ModHook.OnWakingUpEarly += HandleWakingUpEarly;
            ModHook.OnGenerateCustomerVeryEarly += HandleGenerateCustomerVeryEarly;
            ModHook.OnGenerateCustomerNormal += HandleGenerateCustomerNormal;
            ModHook.OnGenerateCustomerVeryLate += HandleGenerateCustomerVeryLate;
            ModHook.OnGameLoadedInit += HandleGameLoadedInit;
            ModHook.OnGameLoadedNormal += HandleGameLoaded;
            ModHook.OnGameLoadedLate += HandleGameLoadedLate;
            ModHook.OnNewGameStarted += HandleNewGameStarted;
            ModHook.OnModConfigApplied += HandleModConfigApplied;
            ModHook.OnShutterClosedLate += HandleShutterClosedLate;
            ModHook.OnGoingSleepLate += HandleGoingSleepLate;

            _hooksRegistered = true;
        }

        private void UnregisterHooks()
        {
            if (!_hooksRegistered) return;

            ModHook.OnModAssetsLoaded -= HandleModAssetsLoaded;
            ModHook.OnModItemDirectoryInit -= HandleModItemDirectoryInit;
            ModHook.OnLootTablesLoaded -= HandleLootTablesLoaded;
            ModHook.OnPlaceInventorInventoryItemLate -= HandlePlaceInventorInventoryItemLate;
            ModHook.OnCreateTooltipLate -= HandleCreateTooltipLate;
            ModHook.OnNetworkUpgradeUnlocked -= HandleNetworkUpgradeUnlocked;
            ModHook.OnHandlingNightlyServicesEarly -= HandleNightlyServicesEarly;
            ModHook.OnWakingUpEarly -= HandleWakingUpEarly;
            ModHook.OnGenerateCustomerVeryEarly -= HandleGenerateCustomerVeryEarly;
            ModHook.OnGenerateCustomerNormal -= HandleGenerateCustomerNormal;
            ModHook.OnGenerateCustomerVeryLate -= HandleGenerateCustomerVeryLate;
            ModHook.OnGameLoadedInit -= HandleGameLoadedInit;
            ModHook.OnGameLoadedNormal -= HandleGameLoaded;
            ModHook.OnGameLoadedLate -= HandleGameLoadedLate;
            ModHook.OnNewGameStarted -= HandleNewGameStarted;
            ModHook.OnModConfigApplied -= HandleModConfigApplied;
            ModHook.OnShutterClosedLate -= HandleShutterClosedLate;
            ModHook.OnGoingSleepLate -= HandleGoingSleepLate;

            _hooksRegistered = false;
        }

        private void RegisterDebugTools()
        {
            try
            {
                ModHelper.AddDebugFunction(
                    ModId,
                    ModHelper.DEBUG_CATEGORY_MODDING,
                    "王尔德人力：打印配置与科技树状态",
                    DumpDiagnosticsToLog,
                    false
                );

                ModHelper.AddDebugFunction(
                    ModId,
                    ModHelper.DEBUG_CATEGORY_MODDING,
                    "王尔德人力：前台刷出全套测试物品(12件)",
                    WildeItemRegistry.SpawnAllDebugItemsToCounter,
                    false
                );
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{ModDisplayName}] 注册调试面板按钮失败（非致命）: {ex.Message}");
            }
        }

        private void HandleModItemDirectoryInit(ModItemDirectory directory)
        {
            LoadConfiguration();
            WildeModSettings.RefreshLocalizedSection(ModId);
            WildeItemRegistry.RegisterItems(directory);
        }

        private void HandleLootTablesLoaded()
        {
            WildeSupplyAndVendorService.OnLootTablesLoaded();
        }

        private void HandlePlaceInventorInventoryItemLate(System.Collections.Generic.List<GameItem> allOwnedItems)
        {
            WildeSupplyAndVendorService.HandlePlaceInventorInventoryItemLate(allOwnedItems);
        }

        private void HandleCreateTooltipLate(RichTextBuilder builder, GameItem item)
        {
            WildeItemRegistry.AppendCustomTooltip(builder, item);
        }

        private void HandleNetworkUpgradeUnlocked(string upgradeId)
        {
            WildeTechTree.HandleNetworkUpgradeUnlockedHook(upgradeId);
            WildeEmployeeContainerService.RebindAllLoadedContainers();
            WildeLifeSupportService.RefreshAllDispenserVisuals();
        }

        private void HandleNightlyServicesEarly()
        {
            // 严格 5 步确定性跨日结算管线 + 每日运营简报聚合
            WildePricingAndDeploymentService.RunDeterministicNightlyPipeline();
            RunMorningStep("employee refresh", WildeLifeSupportService.RunMorningRefresh);
            WildeSaveRepository.SaveToCurrentSave(ModId);
        }

        private void HandleWakingUpEarly()
        {
            RunMorningStep("dispenser refresh", WildeLifeSupportService.RefreshAllDispenserVisuals);
            RunMorningStep("starter pack", WildeStarterAndSanyeService.OnMorningCheckStarterPack);
            RunMorningStep("Sanye relic", WildeStarterAndSanyeService.OnMorningCheckPendingSanyeRelic);
            WildeSaveRepository.SaveToCurrentSave(ModId);
        }

        private static void RunMorningStep(string step, Action run)
        {
            try { run(); }
            catch (Exception ex)
            {
                Debug.LogError($"[{ModDisplayName}] Morning {step} failed: {ex}");
            }
        }

        private void HandleGenerateCustomerVeryEarly(StoreClientManager manager)
        {
            WildeStarterAndSanyeService.OnGenerateCustomerVeryEarly(manager);
            WildeClientOperationsService.OnGenerateCustomerVeryEarly_Returns(manager);
            // 续约访客排在“回来报道”之后、普通顾客之前；VeryLate 处仍保留调用，靠当日守卫去重
            WildeClientOperationsService.OnGenerateCustomerVeryLate_Renewals(manager);
        }

        private void HandleGenerateCustomerNormal(StoreClientManager manager)
        {
            WildeClientOperationsService.OnGenerateCustomerNormal(manager);
        }

        private void HandleGenerateCustomerVeryLate(StoreClientManager manager)
        {
            WildeClientOperationsService.OnGenerateCustomerVeryLate_Renewals(manager);
        }

        private void HandleGameLoadedInit()
        {
            WildeUnitDeploymentService.Clear();
            WildeTechTree.RegisterAll();
        }

        private static void ResetRuntimeSessionCaches()
        {
            WildeUnitDeploymentService.Clear();
            WildeEmployeeContainerService.ClearSessionCaches();
            WildeLifeSupportService.ClearSessionCaches();
            WildeClientOperationsService.ClearSessionCaches();
            WildeCompanionVisualService.ClearAndRestoreSecSlots();
            WildeNativeTradePatches.PurgeCorruptedSoldElementEntries();
            WildePortraitAnchorConfig.LoadOptional(ModId);
            WildeDossierPanel.ClearPortraitAnchorCache();
        }

        private void HandleGameLoaded()
        {
            ResetRuntimeSessionCaches();
            WildeStarterAndSanyeService.EnsureSanyePortraitRegistered();
            WildeTechTree.RegisterAll();
            WildeSaveRepository.LoadForCurrentSave(ModId, "OnGameLoadedNormal");
            WildeEmployeeProfileService.InitializeAllLoadedEmployees();
            if (WildeSaveRepository.Current.Employees.TryGetValue(WildeStarterAndSanyeService.SanyeEmployeeId, out var loadedSanye) && loadedSanye != null)
            {
                if (!WildeSaveRepository.Current.SanyeSpawned)
                {
                    WildeSaveRepository.Current.SanyeSpawned = true;
                    WildeSaveRepository.MarkDirty();
                }
                WildeEmployeeContainerService.EnsurePortraitKey(loadedSanye);
            }
            WildePricingAndDeploymentService.RunOrphanUnitTypeSweep();
            WildePricingAndDeploymentService.ReconcileOrphanedDeploymentsOnLoad();
            if (WildeTechTree.IsMinistry1Unlocked && !WildeSaveRepository.Current.IsSystemUnlocked)
            {
                WildeSaveRepository.Current.IsSystemUnlocked = true;
                WildeSaveRepository.MarkDirty();
            }
        }

        private void HandleGameLoadedLate()
        {
            WildeEmployeeContainerService.RebindAllLoadedContainers();
            WildeStarterAndSanyeService.OnMorningCheckPendingSanyeRelic();
            WildeItemRegistry.RebindAllLoadedColorSigns();
            WildeItemRegistry.RefreshAllLoadedModItemDescriptions();
            WildeLifeSupportService.RefreshAllDispenserVisuals();
        }

        private void HandleNewGameStarted(string scenarioId)
        {
            ResetRuntimeSessionCaches();
            WildeStarterAndSanyeService.EnsureSanyePortraitRegistered();
            WildeTechTree.RegisterAll();
            WildeSaveRepository.ResetForNewGame(scenarioId);

            if (string.Equals(scenarioId, WildeStarterAndSanyeService.StartingScenarioId, StringComparison.OrdinalIgnoreCase))
            {
                WildeStarterAndSanyeService.FinalizeLaborDispatchScenarioStart();
            }
        }

        private void HandleModConfigApplied(string appliedModId)
        {
            if (!string.Equals(appliedModId, ModId, StringComparison.OrdinalIgnoreCase)) return;
            WildeModSettings.LogCurrentSettings();
        }

        private void HandleShutterClosedLate()
        {
            WildeClientOperationsService.ClearDailyReturnQueueGuard();
            WildeSaveRepository.SaveToCurrentSave(ModId);
        }

        private void HandleGoingSleepLate()
        {
            // The late hopper pass may have changed the feed buffer after nightly services.
            WildeSaveRepository.SaveToCurrentSave(ModId);
        }

        public static void DumpDiagnosticsToLog()
        {
            var bal = WildeBalanceConfig.Current;
            var save = WildeSaveRepository.Current;
            Debug.Log(
                $"[{ModDisplayName}] === 诊断快照 ===\n" +
                $"  设置: 调试日志={WildeModSettings.DebugLogEnabled}\n" +
                $"  科技树: 人脉Lv={WildeTechTree.GetMinistryTier()}, 宿舍Lv={WildeTechTree.GetDormTier()}(床位={WildeTechTree.GetDormCapacity()}, 周租=+{WildeTechTree.GetDormWeeklyRent()}), 医生1={WildeTechTree.IsDoctor1Unlocked}, 医生2(强化手术)={WildeTechTree.IsDoctor2Unlocked}\n" +
                $"  维生池: {save.LifeSupportEnergyKcal:N0} kcal / {save.LifeSupportWaterMl:N0} mL | 平衡表: v{bal.Version} ({WildeBalanceConfig.LoadedSource})\n" +
                $"  存档状态: 已载入={WildeSaveRepository.IsLoaded}, 系统解锁={save.IsSystemUnlocked}, 员工数={save.Employees.Count}, 外派数={save.Deployments.Count}"
            );
        }
    }
}
