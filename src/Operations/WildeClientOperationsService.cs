using System;
using System.Collections.Generic;
using UnityEngine;
using WildeHumanMod.Api;
using WildeHumanMod.Config;
using WildeHumanMod.Data;
using WildeHumanMod.Employees;
using WildeHumanMod.Items;
using WildeHumanMod.LifeSupport;
using WildeHumanMod.Story;
using WildeHumanMod.Tech;
using WildeHumanMod.Text;

namespace WildeHumanMod.Operations
{
    public enum BuyerRejectCode
    {
        None = 0,
        Invalid,
        WrongItem,
        WrongRace,
        Dead,
        Fatigue,
        Overdose,
        Starving,
        ContractShort,
        QuotaFull,
        OverBudget,
        BridgeBlocked,
        WrongTag
    }

    public struct CachedBuyerEval
    {
        public bool Accepted;
        public BuyerRejectCode RejectCode;
        public string RejectReason;
        public int TotalPrice;
        public int LiveBudget;
        public double BargainFactor;
        public bool Pinned;
        public string MissingTag;
    }

    public class DeploymentBuyerOrder
    {
        public int RequestedDays;
        public int MaxEmployees = 1;
        public float GroupPremiumMultiplier = 1f;
        public int SoldCount;
        public int RemainingBudget;
        public bool SuppressDefaultGroupRepBonus;
        public string BuyerFaction = "FACTION_LOWER_LEVEL";
        public string Persona = "plain";
        public string OccupationId = string.Empty;
        public string OccupationDisplayName = string.Empty;
        public string RequiredUnitTypeId = "human";
        public string LikedTag = string.Empty;
        public string DislikedTag = string.Empty;
        public List<string> LikedTags = new List<string>();
        public int ConditionCount => LikedTags != null ? LikedTags.Count : 0;
        internal bool UseL1OrderTemplate;
        public bool RequireAtLeastOneLikedTag;

        internal bool IsMultiConditionTagRequired(string tagId) =>
            !UseL1OrderTemplate || WildeDimensionConfig.TryGetDimensionTierIndex(tagId, out _, out _);

        public string MissingRequiredTag = string.Empty;
        public List<string> LikedTagList = new List<string>(1);
        public List<string> DislikedTagList = new List<string>(1);
        public bool RiskBuyer;
        public List<GameItem> TableItemsOrdered = new List<GameItem>();
        public Dictionary<GameItem, CachedBuyerEval> EvalCache = new Dictionary<GameItem, CachedBuyerEval>();
    }

        public class RecruitCandidateOffer
        {
            public EmployeeContainerData Candidate;
            public GameItem TableContainer;
            public int SignCost;
            public bool PlacedOnTable;
            public bool Purchased;
            /// <summary>出身立绘池（scav/lower/miner/courier）——决定求职开场语料族</summary>
            public string OriginPool;
        }

    /// <summary>
    /// 第六阶段全原生客流与柜台交易引擎（v0.7.3）：
    /// - 严格执行人数上限（默认 1 人）、原版预算上限、红字硬拒单与关闭零售加价；
    /// - 精准维护台面报价覆盖表与多件出售兜底，避免重复容器或幽灵员工；
    /// - 按游戏天数做每日客流注入防重，并在读档/开新档时清空会话缓存；
    /// - 归还/续约/求职全链路零硬编码，所有常数读取自 config/wilde_balance.json。
    /// </summary>
    public static partial class WildeClientOperationsService
    {
        public const string RenewalWindowId = "wilde_renewal_choice_tablet";

        private static readonly Dictionary<StoreClient, DeploymentBuyerOrder> ActiveBuyerOrders =
            new Dictionary<StoreClient, DeploymentBuyerOrder>();

        [ThreadStatic]
        private static bool _useL1TemplateForNextBuyer;

        private static readonly Dictionary<StoreClient, RecruitCandidateOffer> ActiveRecruitOffers =
            new Dictionary<StoreClient, RecruitCandidateOffer>();

        private static readonly Dictionary<GameItem, int> ActiveQuoteOverrides =
            new Dictionary<GameItem, int>();

        // 贫穷者以物换物「卖身契」会话跟踪（按 BarterOffer 绑定，防止翻页反复刷词条）
        private static readonly Dictionary<BarterOffer, EmployeeContainerData> BarterContractCandidates =
            new Dictionary<BarterOffer, EmployeeContainerData>();
        private static GameItem _pendingAcceptedBarterContainer;
        private static EmployeeContainerData _pendingAcceptedBarterCandidate;

        // 每日客流注入防重天号（C2）与已入队归还员工防重集合（防止同日重复进场演两次动画/对话）
        private static int _lastReturnInjectDay = -1;
        private static int _lastNormalInjectDay = -1;
        private static int _lastRenewalInjectDay = -1;
        private static readonly HashSet<string> QueuedReturnEmployeeIds =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 当前在柜台办理续约的员工客户跟踪（用于关闭弹窗/手动辞退/按铃跳过时同步收尾，防止锁死）
        private static StoreClient _activeRenewalClient;
        private static string _activeRenewalEmpId;
        private static bool _suppressRenewalOnCloseDismiss;

        private static readonly string[] CandidateNames =
        {
            "wilde_candidate_name_1", "wilde_candidate_name_2", "wilde_candidate_name_3", "wilde_candidate_name_4", "wilde_candidate_name_5", "wilde_candidate_name_6", "wilde_candidate_name_7", "wilde_candidate_name_8",
            "wilde_candidate_name_9", "wilde_candidate_name_10", "wilde_candidate_name_11", "wilde_candidate_name_12", "wilde_candidate_name_13", "wilde_candidate_name_14", "wilde_candidate_name_15", "wilde_candidate_name_16"
        };

        private static readonly Dictionary<string, string> LegacyBridgeTagDisplayNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] VanillaBargainFeatureIds =
        {
            "bargainDiscount", "bargainMarkup", "bargainBuyingMarkup", "bargainBuyingDiscount",
            "blackmailDiscount", "blackmailMarkup", "threatenDiscount", "threatenMarkup"
        };

        /// <summary>
        /// 计算原版议价/打折/加价/勒索/威胁对物品的实时 Final 乘区（与原版 BargainUIManager.BARGAIN_FEATURE_IDS 100% 同源）
        /// </summary>
        public static double GetBargainPriceFactor(GameItem item)
        {
            if (item == null) return 1.0;
            double factor = 1.0;
            for (int i = 0; i < VanillaBargainFeatureIds.Length; i++)
            {
                var feat = item.FindItemFeatureByID(VanillaBargainFeatureIds[i]);
                if (feat != null && !feat.isDisabled)
                {
                    factor *= Math.Max(0.0, 1.0 + (double)feat.GetCurrentValueMod() / 100.0);
                }
            }
            return factor;
        }

        /// <summary>
        /// 将原版打折/加价乘区应用到员工外派基准报价，得到实时议价后的最终成交价
        /// </summary>
        public static int ApplyBargainPriceFactor(GameItem item, int basePrice)
        {
            if (basePrice <= 0) return 0;
            double factor = GetBargainPriceFactor(item);
            return Math.Max(1, (int)Math.Round(basePrice * factor));
        }

        private static int GetLiveClientBudget(StoreClient client, DeploymentBuyerOrder order)
        {
            if (client != null && client.useClientBudget)
            {
                return Math.Max(0, client.GetBudget());
            }
            return order != null ? Math.Max(0, order.RemainingBudget) : 0;
        }

        public static void ClearSessionCaches()
        {
            ActiveBuyerOrders.Clear();
            ActiveRecruitOffers.Clear();
            ActiveQuoteOverrides.Clear();
            BarterContractCandidates.Clear();
            _pendingAcceptedBarterContainer = null;
            _pendingAcceptedBarterCandidate = null;
            QueuedReturnEmployeeIds.Clear();
            _lastReturnInjectDay = -1;
            _lastNormalInjectDay = -1;
            _lastRenewalInjectDay = -1;
            CloseRenewalWindowSafely();
            _activeRenewalClient = null;
            _activeRenewalEmpId = null;
            LegacyBridgeTagDisplayNames.Clear();
        }

        public static void ClearDailyReturnQueueGuard()
        {
            QueuedReturnEmployeeIds.Clear();
        }

        private static bool IsEmployeeReturnAlreadyQueued(StoreClientManager manager, string empId)
        {
            if (string.IsNullOrEmpty(empId)) return true;
            if (QueuedReturnEmployeeIds.Contains(empId)) return true;

            try
            {
                if (PlayerStore.HasInstance && PlayerStore.Instance?.currentClientInstance != null)
                {
                    var cur = PlayerStore.Instance.currentClientInstance.GetClientBlueprint();
                    if (cur != null && cur.identifier != null &&
                        cur.identifier.StartsWith("wilde_return_", StringComparison.OrdinalIgnoreCase) &&
                        cur.identifier.IndexOf(empId, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }

                if (manager?.clientStack != null)
                {
                    foreach (var c in manager.clientStack)
                    {
                        if (c != null && c.identifier != null &&
                            c.identifier.StartsWith("wilde_return_", StringComparison.OrdinalIgnoreCase) &&
                            c.identifier.IndexOf(empId, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        private static int GetCurrentGameDay()
        {
            return WildeHumanMod.Api.VanillaSecurityBridge.GetCurrentDay();
        }

        public static string GetTagDisplayName(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return WildeText.Get("wilde_tag_missing");
            string canonical = WildeTagPoolConfig.ResolveAlias(tag);
            if (ModEntry.DispatchRegistry != null &&
                ModEntry.DispatchRegistry.TryGetTagDefinition(canonical, out var def) &&
                def != null)
            {
                string label = WildeTagPoolConfig.ResolveDisplayName(def);
                return !string.IsNullOrEmpty(label) ? label : canonical;
            }
            if (LegacyBridgeTagDisplayNames.TryGetValue(canonical, out var legacyName) && !string.IsNullOrEmpty(legacyName))
            {
                return legacyName;
            }
            string builtinName = WildeTagPoolConfig.ResolveBuiltinTagName(canonical);
            return !string.IsNullOrEmpty(builtinName) ? builtinName : canonical;
        }

        public static bool TryGetBuyerOrder(StoreClient client, out DeploymentBuyerOrder order)
        {
            if (client != null && ActiveBuyerOrders.TryGetValue(client, out order) && order != null)
            {
                return true;
            }
            order = null;
            return false;
        }

        public static bool TryGetRecruitOffer(StoreClient client, out RecruitCandidateOffer offer)
        {
            if (client != null && ActiveRecruitOffers.TryGetValue(client, out offer) && offer != null)
            {
                return true;
            }
            offer = null;
            return false;
        }

        public static bool TryGetActiveQuotePrice(GameItem item, out int price)
        {
            if (item != null && ActiveQuoteOverrides.TryGetValue(item, out price))
            {
                return true;
            }
            price = 0;
            return false;
        }

        #region 每日客流注入（按游戏天号防重）

        public static void OnGenerateCustomerVeryEarly_Returns(StoreClientManager manager)
        {
            if (manager == null) return;
            int day = GetCurrentGameDay();
            if (day >= 0 && _lastReturnInjectDay == day) return;

            var save = WildeSaveRepository.Current;
            if (save.PendingReturns == null || save.PendingReturns.Count == 0) return;

            var bal = WildeBalanceConfig.Current.Operations;
            var validIds = new List<string>();
            foreach (var id in save.PendingReturns)
            {
                if (!string.IsNullOrEmpty(id) &&
                    save.Employees.TryGetValue(id, out var employee) && employee != null &&
                    !EmployeeUnitAvailability.IsSuspended(employee) &&
                    !validIds.Contains(id) &&
                    !IsEmployeeReturnAlreadyQueued(manager, id))
                {
                    validIds.Add(id);
                }
            }
            if (validIds.Count == 0)
            {
                save.PendingReturns.RemoveAll(id => string.IsNullOrEmpty(id) || !save.Employees.ContainsKey(id));
                return;
            }

            if (day >= 0) _lastReturnInjectDay = day;

            QueueReturnGroups(manager, save, validIds);
        }

        private static bool IsDeceasedReturn(WildeSaveState save, string id) =>
            save.Employees.TryGetValue(id, out var employee) && employee?.VisualTier == EmployeeVisualTier.Grey_Dead;

        private static void QueueReturnGroups(StoreClientManager manager, WildeSaveState save, List<string> ids)
        {
            int maxPerBatch = Math.Max(1, WildeBalanceConfig.Current.Operations.BatchReturnMaxContainers);
            var living = ids.FindAll(id => !IsDeceasedReturn(save, id));
            var deceased = ids.FindAll(id => IsDeceasedReturn(save, id));
            // AddNextClient inserts at the head. Queue the security handover first,
            // then the living batches, so living employees keep their previous priority.
            QueueReturnGroup(manager, deceased, maxPerBatch);
            QueueReturnGroup(manager, living, maxPerBatch);
        }

        private static void QueueReturnGroup(StoreClientManager manager, List<string> ids, int maxPerBatch)
        {
            if (ids.Count == 0) return;
            for (int start = (ids.Count - 1) / maxPerBatch * maxPerBatch; start >= 0; start -= maxPerBatch)
                QueueReturnBatch(manager, ids.GetRange(start, Math.Min(maxPerBatch, ids.Count - start)));
        }

        private static void QueueReturnBatch(StoreClientManager manager, List<string> employees)
        {
            try
            {
                var client = CreateReturnClient(employees, isCollective: employees.Count > 1);
                manager.AddNextClient(client);
                if (!manager.clientStack.Contains(client))
                {
                    Debug.LogWarning($"[{ModEntry.ModDisplayName}] Return queue declined {client.identifier}.");
                    return;
                }
                foreach (string id in employees) QueuedReturnEmployeeIds.Add(id);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[{ModEntry.ModDisplayName}] Could not queue returns for {string.Join(", ", employees)}: {ex}");
            }
        }

        public static Func<List<GameItem>> GetExtensionShowcaseSigns { get; set; }
        public static Func<GameItem, bool> IsExtensionSignRecruitMode { get; set; }
        public static Action<StoreClientManager, GameItem> QueueExtensionSignVisitor { get; set; }
        public static Action<StoreClientManager, GameItem, bool> QueueExtensionSignVisitorTyped { get; set; }

        internal static void GetSignModes(List<GameItem> activeSigns, List<GameItem> extensionSigns,
            out bool l1Solicit, out bool l1Recruit, out List<GameItem> extSolicit, out List<GameItem> extRecruit)
        {
            l1Solicit = false;
            l1Recruit = false;
            for (int i = 0; i < activeSigns.Count; i++)
            {
                var s = activeSigns[i];
                if (s == null) continue;
                if (WildeItemRegistry.IsColorSignRecruitMode(s)) l1Recruit = true;
                else l1Solicit = true;
            }

            extSolicit = new List<GameItem>();
            extRecruit = new List<GameItem>();
            bool extEnabled = IsExtensionSignRecruitMode != null && extensionSigns != null && extensionSigns.Count > 0 &&
                              (QueueExtensionSignVisitorTyped != null || QueueExtensionSignVisitor != null);
            if (extEnabled)
            {
                for (int i = 0; i < extensionSigns.Count; i++)
                {
                    var s = extensionSigns[i];
                    if (s == null) continue;
                    bool isRec = IsExtensionSignRecruitMode(s);
                    if (isRec) extRecruit.Add(s);
                    else extSolicit.Add(s);
                }
            }

        }

        /// <summary>
        /// 为动态生成的客户分配当日队列内唯一且有界的 identifier（避免撞车原版默认 "NO_ID" 被 ClientGenCheck 去重，
        /// 同时复用 1..N 固定序号防止持久化 clientTracker/permanentClientTracker 字典随存档无限膨胀）。
        /// </summary>
        public static string AssignUniqueClientIdentifier(StoreClient client, string prefix, StoreClientManager manager = null)
        {
            if (client == null) return string.Empty;
            string safePrefix = string.IsNullOrWhiteSpace(prefix) ? "wilde_client" : prefix.Trim();
            var stack = manager?.clientStack ?? (PlayerStore.HasInstance ? PlayerStore.Instance?.storeClientManager?.clientStack : null);
            int slot = 1;
            string id = $"{safePrefix}_{slot}";
            while (stack != null && stack.Exists(c => c != null && !ReferenceEquals(c, client) &&
                string.Equals(c.identifier, id, StringComparison.Ordinal)))
            {
                slot++;
                id = $"{safePrefix}_{slot}";
            }
            client.identifier = id;
            client.cooldown = 0;
            return id;
        }

        private static void QueueExtensionVisitors(StoreClientManager manager, List<GameItem> extRecruit,
            List<GameItem> extSolicit, int extBuyers)
        {
            var typed = QueueExtensionSignVisitorTyped;
            var legacy = QueueExtensionSignVisitor;
            GameItem Pick(List<GameItem> signs) => signs.Count == 1 ? signs[0] :
                signs[UnityEngine.Random.Range(0, signs.Count)];
            if (extRecruit.Count > 0)
            {
                var sign = Pick(extRecruit);
                if (typed != null) typed(manager, sign, true);
                else legacy?.Invoke(manager, sign);
            }
            var sources = extSolicit.Count > 0 ? extSolicit : extRecruit;
            if (sources.Count == 0 || (typed == null && extSolicit.Count == 0)) return;
            for (int i = 0; i < extBuyers; i++)
            {
                var sign = Pick(sources);
                if (typed != null) typed(manager, sign, false);
                else legacy?.Invoke(manager, sign);
            }
        }

        public static void OnGenerateCustomerNormal(StoreClientManager manager)
        {
            if (manager == null) return;
            if (!WildeTechTree.IsMinistry1Unlocked) return;

            int day = GetCurrentGameDay();
            if (day >= 0 && _lastNormalInjectDay == day) return;
            if (day >= 0) _lastNormalInjectDay = day;

            var ops = WildeBalanceConfig.Current.Operations;

            // 1. 遵循原版招牌效果：扫描展示橱窗内的 L1 霓虹灯牌与扩展灯牌（如 L2 风月灯牌），统一按在职人数 N 分配客流
            var extensionSigns = GetExtensionShowcaseSigns?.Invoke();
            GetSignModes(WildeItemRegistry.GetActiveShowcaseColorSigns(), extensionSigns,
                out bool l1Solicit, out bool l1Recruit, out var extSolicit, out var extRecruit);
            // Without a mode resolver only the original callback can interpret a sign.
            if (IsExtensionSignRecruitMode == null && QueueExtensionSignVisitor != null)
            {
                var legacySign = extensionSigns?.Find(sign => sign != null);
                if (legacySign != null) QueueExtensionSignVisitor(manager, legacySign);
            }
            int livingCount = WildeOrderSynergy.CountLivingEmployees();
            WildeOrderSynergy.PlanDailyBuyerSlots(
                l1Solicit,
                extSolicit.Count > 0,
                l1Recruit,
                extRecruit.Count > 0 && QueueExtensionSignVisitorTyped != null,
                livingCount,
                () => UnityEngine.Random.value,
                out int l1Buyers,
                out int extBuyers,
                out bool spawnL1Recruit,
                out _);

            void QueueUnique(StoreClient client, string prefix)
            {
                if (client == null) return;
                AssignUniqueClientIdentifier(client, prefix, manager);
                manager.AddClient(client);
            }

            if (WildeLaborMarket.ExtraApplicant) QueueUnique(CreateRecruitCandidateClient(), "wilde_recruit");
            if (spawnL1Recruit) QueueUnique(CreateRecruitCandidateClient(), "wilde_recruit");
            QueueExtensionVisitors(manager, extRecruit, extSolicit, extBuyers);
            for (int i = 0; i < l1Buyers; i++)
            {
                // 灯牌处于招募模式（且没有招揽灯牌）时，名额里出的应当是候选而不是外派买家
                if (!l1Solicit && l1Recruit) QueueUnique(CreateRecruitCandidateClient(), "wilde_recruit");
                else QueueUnique(CreateNativeDeploymentBuyerClient(), "wilde_buyer");
            }

            // 2. 同行商人（职业补给 + 灰字回收）：解锁人脉 1 后每周一（day % 7 == 1）固定来访一次
            if (day > 0 && ops.PeerMerchantWeekday >= 0)
            {
                int targetWeekday = ((ops.PeerMerchantWeekday % 7) + 7) % 7;
                if ((day % 7) == targetWeekday &&
                    (ops.PeerMerchantDailyChanceOnWeekday >= 1f || UnityEngine.Random.value < ops.PeerMerchantDailyChanceOnWeekday))
                {
                    manager.AddClient(WildeSupplyAndVendorService.CreatePeerMerchantClient());
                }
            }
        }

        public static void OnGenerateCustomerVeryLate_Renewals(StoreClientManager manager)
        {
            if (manager == null) return;
            int day = GetCurrentGameDay();
            if (day >= 0 && _lastRenewalInjectDay == day) return;

            var save = WildeSaveRepository.Current;
            if (save.PendingRenewals == null || save.PendingRenewals.Count == 0) return;

            if (day >= 0) _lastRenewalInjectDay = day;

            foreach (var empId in new List<string>(save.PendingRenewals))
            {
                if (!save.Employees.TryGetValue(empId, out var emp) || emp == null) continue;
                if (emp.VisualTier == EmployeeVisualTier.Grey_Dead || emp.IsDeployed || EmployeeUnitAvailability.IsSuspended(emp)) continue;
                // 续约客挂在当日队尾（AddClient），符合「早归还 → 中段业务 → 队尾续约」顺序
                manager.AddClient(CreateRenewalClient(empId));
            }
        }

        #endregion

        #region 5. 供 F9 调试菜单使用的原生召唤入口（B3：调试叫回同步清理外派记录）

        public static string SummonDeploymentBuyerForDebug()
        {
            if (!PlayerStore.HasInstance || PlayerStore.Instance.storeClientManager == null)
                return WildeText.Get("wilde_debug_buyer_store");

            var client = CreateNativeDeploymentBuyerClient();
            PlayerStore.Instance.storeClientManager.AddNextClient(client);
            if (!PlayerStore.Instance.IsClientPresent())
            {
                try { PlayerStore.Instance.TryCallNextClient(); } catch { }
            }
            return WildeText.Get("wilde_debug_buyer_added");
        }

        public static string SummonRecruitCandidateForDebug()
        {
            if (!PlayerStore.HasInstance || PlayerStore.Instance.storeClientManager == null)
                return WildeText.Get("wilde_debug_recruit_store");

            var client = CreateRecruitCandidateClient();
            PlayerStore.Instance.storeClientManager.AddNextClient(client);
            if (!PlayerStore.Instance.IsClientPresent())
            {
                try { PlayerStore.Instance.TryCallNextClient(); } catch { }
            }
            return WildeText.Get("wilde_debug_recruit_added");
        }

        public static string SummonExistingReturnForDebug()
        {
            if (!PlayerStore.HasInstance || PlayerStore.Instance.storeClientManager == null)
                return WildeText.Get("wilde_debug_store_closed");

            var mgr = PlayerStore.Instance.storeClientManager;
            var save = WildeSaveRepository.Current;
            var batch = new List<string>();
            if (save.PendingReturns != null && save.PendingReturns.Count > 0)
            {
                foreach (var id in save.PendingReturns)
                {
                    if (!string.IsNullOrEmpty(id) &&
                        save.Employees.TryGetValue(id, out var employee) && employee != null &&
                        !EmployeeUnitAvailability.IsSuspended(employee) &&
                        !batch.Contains(id) &&
                        !IsEmployeeReturnAlreadyQueued(mgr, id))
                    {
                        batch.Add(id);
                    }
                }
                if (batch.Count == 0)
                {
                    return WildeText.Get("wilde_debug_return_queued");
                }
            }
            else
            {
                // B3：若强行提前叫回外派中员工，同步清理其 Deployments 记录并挂上疲惫，防止夜间重复归还
                foreach (var kv in save.Employees)
                {
                    var emp = kv.Value;
                    if (emp == null || !emp.IsDeployed || EmployeeUnitAvailability.IsSuspended(emp)) continue;
                    if (IsEmployeeReturnAlreadyQueued(mgr, kv.Key)) continue;

                    var rec = save.Deployments.Find(d => d != null && string.Equals(d.EmployeeId, kv.Key, StringComparison.OrdinalIgnoreCase));
                    if (rec != null)
                    {
                        emp.FatigueDaysRemaining += WildeDispatchEconomy.GetReturnFatigue(emp, rec.DaysTotal);
                        emp.AntiFatigueDosesThisCycle = 0;
                        save.Deployments.Remove(rec);
                    }

                    batch.Add(kv.Key);
                    WildeUnitDeploymentService.QueueReturn(save, emp, rec);
                }
                WildeSaveRepository.MarkDirty();
            }

            if (batch.Count == 0)
            {
                return WildeText.Get("wilde_debug_return_empty");
            }

            int day = GetCurrentGameDay();
            if (day >= 0) _lastReturnInjectDay = day;

            QueueReturnGroups(mgr, save, batch);
            if (!PlayerStore.Instance.IsClientPresent())
            {
                try { PlayerStore.Instance.TryCallNextClient(); } catch { }
            }
            return WildeText.Get("wilde_debug_return_added", batch.Count);
        }


        private static void DismissClientSafely(StoreClient activeClient)
        {
            if (activeClient != null && PlayerStore.HasInstance &&
                PlayerStore.Instance.currentClientInstance?.GetClientBlueprint() == activeClient)
            {
                try
                {
                    activeClient.tryInterceptDismiss = null;
                    PlayerStore.Instance.DismissCurrentClient(true, true, true);
                }
                catch { }
            }
        }

        #endregion
    }
}
