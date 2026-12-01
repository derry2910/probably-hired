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
    public static partial class WildeClientOperationsService
    {
        #region 3. 原生队首归还（单人<=3 / 集体>3，防重复交接 + 多槽位物品放回）

        /// <summary>
        /// 可选子 Mod 回归对白接管委托（返回 null 或空串则回退 L1 默认对白；参数：归还员工列表、是否集体、阵营短码、待结算小费总额）。
        /// </summary>
        public static Func<List<EmployeeContainerData>, bool, string, int, string> CustomReturnDialogueResolver { get; set; }

        public static StoreClient CreateReturnClient(List<string> empIds, bool isCollective)
        {
            var save = WildeSaveRepository.Current;
            var bal = WildeBalanceConfig.Current.Operations;
            int repCount = Math.Min(empIds.Count, Math.Max(1, Math.Min(3, bal.BatchReturnMaxRepresentatives)));

            var names = new List<string>();
            var empObjects = new List<EmployeeContainerData>();
            string firstPortrait = string.Empty;
            foreach (var id in empIds)
            {
                if (save.Employees.TryGetValue(id, out var e) && e != null)
                {
                    WildeEmployeeContainerService.EnsurePortraitKey(e);
                    if (string.IsNullOrEmpty(firstPortrait))
                    {
                        firstPortrait = e.PortraitKey;
                    }
                    empObjects.Add(e);
                    names.Add(e.VisualTier == EmployeeVisualTier.Grey_Dead ? $"{e.DisplayName}(已故)" : e.DisplayName);
                }
            }

            string speaker = empIds.Count > 1
                ? $"{string.Join("、", names)}（共{repCount}人归队）"
                : (names.Count > 0 ? names[0] : "归队员工");
            bool handedOver = false;

            var client = new StoreClient();
            client.identifier = $"wilde_return_{string.Join("_", empIds)}";
            client.AddTag("wilde_client_return");
            client.displayName = speaker;
            client.realName = speaker;
            if (!string.IsNullOrEmpty(firstPortrait))
            {
                client.spriteName = firstPortrait;
                client.possibleSprites = new List<string> { firstPortrait };
            }
            client.clientIntent = StoreClient.ClientIntent.DIALOGUE;
            client.isBargainAvailable = false;
            client.dismissable = false;
            client.nonShootable = true;

            void DoHandoverOnce()
            {
                if (handedOver) return;
                handedOver = true;
                ExecuteReturnHandover(empIds);
                DismissClientSafely(client);
            }

            string returnFaction = (empObjects.Count > 0 && !string.IsNullOrEmpty(empObjects[0].LastDeploymentFaction))
                ? empObjects[0].LastDeploymentFaction
                : "FACTION_LOWER_LEVEL";
            string returnFactionCode = GetFactionShortCode(returnFaction);

            int totalPendingTip = 0;
            for (int i = 0; i < empObjects.Count; i++)
            {
                if (empObjects[i] != null && empObjects[i].PendingReturnTip > 0)
                {
                    totalPendingTip += empObjects[i].PendingReturnTip;
                }
            }

            string returnText = null;
            try
            {
                returnText = CustomReturnDialogueResolver?.Invoke(empObjects, isCollective, returnFactionCode, totalPendingTip);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[{ModEntry.ModDisplayName}] CustomReturnDialogueResolver 异常，回退 L1 默认回归台词: {ex.Message}");
                returnText = null;
            }

            if (string.IsNullOrEmpty(returnText))
            {
                string returnPrefix = isCollective
                    ? $"wilde_line_return_batch_{returnFactionCode}"
                    : $"wilde_line_return_solo_{returnFactionCode}";
                int returnVariantCount = isCollective ? 2 : 3;
                object returnArg = isCollective
                    ? (object)empIds.Count
                    : (names.Count > 0 ? names[0] : speaker);
                returnText = WildeText.Pick(returnPrefix, returnVariantCount, returnArg);

                if (totalPendingTip > 0)
                {
                    string tipKey = $"wilde_line_return_tip_{returnFactionCode}";
                    if (!WildeText.HasKey(tipKey)) tipKey = "wilde_line_return_tip_ll";
                    string tipLine = WildeText.Get(tipKey, totalPendingTip);
                    if (!string.IsNullOrEmpty(tipLine))
                    {
                        returnText = $"{returnText}|{tipLine}";
                    }
                }
            }

            var dlg = WildeText.BuildMultiSentenceDialogue(speaker, returnText, DoHandoverOnce);

            client.tryInterceptDismiss = () =>
            {
                DoHandoverOnce();
                return false;
            };
            client.OnArrival = () =>
            {
                // 终极防重守卫：若此批次所有员工已被更早的归还客户交接完成，直接静默离场，绝不重复播台词
                var curSave = WildeSaveRepository.Current;
                bool anyPending = false;
                if (curSave?.PendingReturns != null)
                {
                    foreach (var id in empIds)
                    {
                        if (curSave.PendingReturns.Contains(id))
                        {
                            anyPending = true;
                            break;
                        }
                    }
                }
                if (!anyPending)
                {
                    handedOver = true;
                    client.mainDialogue = null;
                    foreach (var id in empIds) QueuedReturnEmployeeIds.Remove(id);
                    DismissClientSafely(client);
                    return;
                }

                if (empObjects.Count > 1)
                {
                    WildeCompanionVisualService.ShowCollectiveReturnCompanions(empObjects);
                }
            };
            client.OnDismiss = () =>
            {
                foreach (var id in empIds) QueuedReturnEmployeeIds.Remove(id);
            };
            client.mainDialogue = dlg;
            client.CompleteClientCreation(true);
            return client;
        }

        private static void ExecuteReturnHandover(List<string> empIds)
        {
            var save = WildeSaveRepository.Current;
            int handedCount = 0;

            foreach (var id in empIds)
            {
                QueuedReturnEmployeeIds.Remove(id);
                // B2：严格防重——仅处理当前仍在 PendingReturns 队列中的员工，避免重复刷出容器
                if (!save.PendingReturns.Remove(id)) continue;
                if (!save.Employees.TryGetValue(id, out var emp) || emp == null) continue;

                int pendingTip = Math.Max(0, emp.PendingReturnTip);
                if (pendingTip > 0)
                {
                    emp.PendingReturnTip = 0;
                    ModHelper.AddCredit(pendingTip, true);
                    if (PlayerStore.HasInstance)
                    {
                        PlayerStore.Instance.AddNightLog(
                            WildeText.Get(
                                "wilde_brief_tip_return",
                                emp.DisplayName,
                                pendingTip,
                                WildePricingAndDeploymentService.GetFactionLabel(emp.LastDeploymentFaction)
                            ),
                            "#FFD27D"
                        );
                    }
                }

                emp.IsDeployed = false;
                var container = WildeEmployeeContainerService.SpawnEmployeeContainer(emp, moveToFrontCounter: true);
                if (container != null && emp.InternalGridItems != null && emp.InternalGridItems.Count > 0)
                {
                    RestoreSnapshotItemsIntoContainer(container, emp.InternalGridItems);
                }
                if (container != null)
                {
                    WildeEquipmentTagService.SyncEquipmentTags(emp, container);
                    WildeEmployeeContainerService.RefreshContainerLayoutAndVisuals(container);
                }
                emp.InternalGridItems?.Clear();
                handedCount++;
            }

            WildeSaveRepository.MarkDirty();
            WildeLifeSupportService.RefreshAllDispenserVisuals();

            if (handedCount > 0 && PlayerStore.HasInstance)
            {
                PlayerStore.Instance.AddNightLog(WildeText.Get("wilde_brief_return_handover", handedCount), "#52F2C2");
            }
        }

        /// <summary>
        /// B7：按槽位类型与空位依次放回随身剩物（含 L1-1 装备槽位与耐久恢复），放不下再安全送往前台，避免多件物品互相覆盖
        /// </summary>
        private static void RestoreSnapshotItemsIntoContainer(GameItem container, List<InternalSlotItemSnapshot> snapshots)
        {
            var invs = GraphUtils.FindAllChildrenType<GameInventory>(container, null, null);

            foreach (var snap in snapshots)
            {
                if (snap == null || string.IsNullOrEmpty(snap.ItemId)) continue;
                try
                {
                    var item = ModHelper.SpawnItem(snap.ItemId);
                    if (item == null) continue;
                    ModHelper.SetItemOwnerShip(item, true);
                    if (snap.StackCount > 1)
                    {
                        try { item.SetAmount(snap.StackCount); } catch { }
                    }

                    if (!string.IsNullOrEmpty(snap.EquipSlot))
                    {
                        if (snap.EquipmentDurability >= 0)
                        {
                            WildeEquipmentTagService.SetItemDurability(item, snap.EquipmentDurability);
                        }
                        var eqSlot = WildeEmployeeContainerService.GetEquipmentSlot(container, snap.EquipSlot);
                        if (eqSlot != null && eqSlot.childItem == null &&
                            (eqSlot.mayInventoryAddItemFunc == null || eqSlot.mayInventoryAddItemFunc(item, eqSlot)) &&
                            eqSlot.UncheckedAccept(item))
                        {
                            continue;
                        }
                    }

                    WildeDailyBriefing.MoveItemWithOverflowFallback(item, invs);
                }
                catch { }
            }
            WildeEmployeeContainerService.RefreshContainerLayoutAndVisuals(container);
        }

        #endregion

        #region 4. 队尾续约（零硬编码倍率 + 击毙防重复容器）

        public static StoreClient CreateRenewalClient(string empId)
        {
            var save = WildeSaveRepository.Current;
            save.Employees.TryGetValue(empId, out var emp);
            string speaker = emp != null ? emp.DisplayName : "到期员工";

            var client = new StoreClient();
            client.AddTag("wilde_client_renewal");
            client.displayName = WildeText.Get("wilde_renewal_title", speaker);
            client.realName = speaker;
            if (emp != null)
            {
                WildeEmployeeContainerService.EnsurePortraitKey(emp);
                if (!string.IsNullOrEmpty(emp.PortraitKey))
                {
                    client.spriteName = emp.PortraitKey;
                    client.possibleSprites = new List<string> { emp.PortraitKey };
                }
            }
            client.clientIntent = StoreClient.ClientIntent.DIALOGUE;
            client.isBargainAvailable = false;
            client.dismissable = false;

            var dlg = WildeText.BuildMultiSentenceDialogue(
                speaker,
                WildeText.Get("wilde_line_renewal_greeting", emp?.Satisfaction ?? 60),
                () => OpenRenewalChoicePanel(empId, client)
            );

            client.mainDialogue = dlg;
            client.onShotDead = () =>
            {
                if (emp != null) HandleEmployeeClientShotDead(emp);
                save.PendingRenewals.Remove(empId);
            };
            client.CompleteClientCreation(true);
            return client;
        }

        private static void OpenRenewalChoicePanel(string empId, StoreClient activeClient)
        {
            var mgr = CustomUIManager.Instance;
            var save = WildeSaveRepository.Current;
            if (mgr == null || !save.PendingRenewals.Contains(empId) || !save.Employees.TryGetValue(empId, out var emp) || emp == null)
            {
                DismissClientSafely(activeClient);
                return;
            }

            var ops = WildeBalanceConfig.Current.Operations;
            int renew7 = Mathf.RoundToInt(emp.AppearanceBasePrice * ops.RenewalCostMultiplier7d);
            int renew14 = Mathf.RoundToInt(emp.AppearanceBasePrice * ops.RenewalCostMultiplier14d);
            int renewLife = Mathf.RoundToInt(emp.AppearanceBasePrice * ops.RenewalCostMultiplierLifetime);
            int tier = WildeTechTree.GetMinistryTier();

            try
            {
                if (mgr.IsOpen(RenewalWindowId)) mgr.CloseWindow(RenewalWindowId);

                var b = CustomUIManager.Window(RenewalWindowId, WildeText.Get("wilde_ui_renew_window_title", emp.DisplayName), null)
                    .SetSize(580f, 250f)
                    .Center()
                    .SetDraggable(true)
                    .SetCloseOnEscape(false);

                b.AddHeader(WildeText.Get("wilde_ui_renew_header", emp.DisplayName, emp.AppearanceBasePrice, emp.Satisfaction));
                b.AddLabel(WildeText.JoinPipeForLabel(WildeText.Get("wilde_ui_renew_prompt")));
                b.AddSpace(8f);

                b.BeginRow(6f, TextAnchor.MiddleRight);
                b.AddFlexibleSpace();
                b.AddButton(WildeText.Get("wilde_ui_renew_7", renew7), () => TryConfirmRenewal(emp, 7, renew7, activeClient), "btn_ren_7");
                if (tier >= 2) b.AddButton(WildeText.Get("wilde_ui_renew_14", renew14), () => TryConfirmRenewal(emp, 14, renew14, activeClient), "btn_ren_14");
                if (tier >= 3) b.AddButton(WildeText.Get("wilde_ui_renew_life", renewLife), () => TryConfirmRenewal(emp, -1, renewLife, activeClient), "btn_ren_life");
                b.AddButton(WildeText.Get("wilde_ui_renew_peace"), () =>
                {
                    WildePricingAndDeploymentService.PeacefulEndContract(emp.EmployeeId);
                    mgr.CloseWindow(RenewalWindowId);
                    DismissClientSafely(activeClient);
                }, "btn_ren_peace");
                b.End();

                b.Show();
            }
            catch
            {
                DismissClientSafely(activeClient);
            }
        }

        private static void TryConfirmRenewal(EmployeeContainerData emp, int days, int cost, StoreClient activeClient)
        {
            if (PlayerStore.HasInstance && !PlayerStore.Instance.HasCredit(cost))
            {
                PlayerStore.Instance.AddNightLog(
                    WildeText.Get("wilde_brief_renew_fail", cost, PlayerStore.Instance.GetCash()),
                    "#FFAA44"
                );
                return;
            }

            ModHelper.AddCredit(-cost, true);
            emp.ContractDaysRemaining = days;
            WildeSaveRepository.Current.PendingRenewals.Remove(emp.EmployeeId);
            WildeSaveRepository.MarkDirty();

            if (PlayerStore.HasInstance)
            {
                string term = days < 0
                    ? WildeText.Get("wilde_manual_contract_forever")
                    : WildeText.Get("wilde_manual_contract_days", days);
                PlayerStore.Instance.AddNightLog(
                    WildeText.Get("wilde_brief_renew_done", emp.DisplayName, term, cost),
                    "#98FB98"
                );
            }

            CustomUIManager.Instance?.CloseWindow(RenewalWindowId);
            DismissClientSafely(activeClient);
        }

        /// <summary>
        /// B5：击毙员工类来访者时，优先把店内现存容器就地转灰字，仅在无现存容器时才新建，防止重复容器
        /// </summary>
        private static void HandleEmployeeClientShotDead(EmployeeContainerData emp)
        {
            if (emp == null) return;
            emp.VisualTier = EmployeeVisualTier.Grey_Dead;
            emp.IsDeployed = false;

            WildePricingAndDeploymentService.ApplyReputationPenalty(
                WildeBalanceConfig.Current.ReputationPenalties.NeglectDeathInStore,
                $"柜台击毙员工类来访者({emp.DisplayName})"
            );
            WildeStarterAndSanyeService.DropSanyeRelicIfEligible(emp);

            GameItem existingContainer = null;
            foreach (var c in WildeLifeSupportService.FindAllStoreItemsWithTag(WildeItemIds.TagEmployeeContainer))
            {
                if (string.Equals(WildeEmployeeContainerService.GetEmployeeId(c), emp.EmployeeId, StringComparison.OrdinalIgnoreCase))
                {
                    existingContainer = c;
                    break;
                }
            }

            if (existingContainer != null)
            {
                WildeEmployeeContainerService.RefreshContainerLayoutAndVisuals(existingContainer);
            }
            else
            {
                WildeEmployeeContainerService.SpawnEmployeeContainer(emp, moveToFrontCounter: true);
            }

            if (PlayerStore.HasInstance)
            {
                PlayerStore.Instance.AddNightLog(WildeText.Get("wilde_brief_client_shot", emp.DisplayName), "#FF5555");
            }
        }

        #endregion
    }
}
