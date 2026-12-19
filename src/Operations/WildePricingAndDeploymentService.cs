using WildeHumanMod.Api;
using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using WildeHumanMod.Config;
using WildeHumanMod.Data;
using WildeHumanMod.Employees;
using WildeHumanMod.Items;
using WildeHumanMod.LifeSupport;
using WildeHumanMod.Story;
using WildeHumanMod.Text;

namespace WildeHumanMod.Operations
{
    public class DeploymentQuoteResult
    {
        public bool IsRejected;
        public string RejectReason = string.Empty;
        public int RequestedDays;
        public int ActualDays;
        public int DailyPrice;
        public int VirginFirstDayBonus;
        public int TotalPrice;
        public readonly List<string> MatchedDimensionIds = new List<string>();
        public string BreakdownText = string.Empty;
    }

    /// <summary>
    /// 第七阶段核心引擎：v1.1 定价公式、红字拒单分级、阶段一外派结算、阶段二致死/叛逃/契约递减与辞退/和平解约
    /// </summary>
    public static class WildePricingAndDeploymentService
    {
        /// <summary>
        /// 核心议价基座查询：获取指定 Tag 命中喜好时的有效乘区加成（优先读 Tag 档案 LikedPriceBonus，空值回退全局配置）
        /// </summary>
        public static float GetEffectiveTagLikedBonus(string tagId)
        {
            if (!string.IsNullOrEmpty(tagId) &&
                ModEntry.DispatchRegistry != null &&
                ModEntry.DispatchRegistry.TryGetTagDefinition(tagId, out var def) &&
                def?.LikedPriceBonus != null)
            {
                return def.LikedPriceBonus.Value;
            }
            return WildeBalanceConfig.Current.PricingAndEconomy.LikedTagPriceBonus;
        }

        /// <summary>
        /// 核心议价基座查询：获取指定 Tag 命中厌恶时的有效乘区扣减（优先读 Tag 档案 DislikedPricePenalty，空值回退全局配置）
        /// </summary>
        public static float GetEffectiveTagDislikedPenalty(string tagId)
        {
            if (!string.IsNullOrEmpty(tagId) &&
                ModEntry.DispatchRegistry != null &&
                ModEntry.DispatchRegistry.TryGetTagDefinition(tagId, out var def) &&
                def?.DislikedPricePenalty != null)
            {
                return def.DislikedPricePenalty.Value;
            }
            return WildeBalanceConfig.Current.PricingAndEconomy.DislikedTagPricePenalty;
        }

        public static DeploymentQuoteResult EvaluateDeploymentOffer(
            EmployeeContainerData emp,
            GameItem containerItem,
            int requestedDays,
            List<string> buyerLikedTags,
            List<string> buyerDislikedTags)
        {
            var res = new DeploymentQuoteResult { RequestedDays = Math.Max(1, requestedDays) };
            if (emp == null)
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get("wilde_reason_invalid_employee");
                return res;
            }

            if (EmployeeUnitAvailability.IsSuspended(emp))
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get("wilde_reason_unavailable");
                return res;
            }

            WildeEmployeeContainerService.RefreshVisualTier(emp);
            var bal = WildeBalanceConfig.Current;

            if (emp.VisualTier == EmployeeVisualTier.Grey_Dead)
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get("wilde_reason_dead_specialist");
                return res;
            }
            if (emp.IsDeployed)
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get("wilde_reason_away");
                return res;
            }
            if (emp.ContractDaysRemaining == 0)
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get("wilde_reason_expired");
                return res;
            }
            WildeDispatchEconomy.GetDispatchHealth(emp, containerItem, out bool fatigueOk, out bool injuryOk, out bool vitalsOk);
            bool mechanical = EmployeeUnitAvailability.IsNonBiological(emp);
            if (!fatigueOk)
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get("wilde_reason_fatigued", emp.FatigueDaysRemaining);
                return res;
            }
            if (!injuryOk)
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get("wilde_reason_injury");
                return res;
            }
            if (!vitalsOk)
            {
                res.IsRejected = true;
                res.RejectReason = WildeText.Get(mechanical ? "wilde_reason_unavailable" : "wilde_reason_starving");
                return res;
            }

            int actualDays = res.RequestedDays;
            if (emp.ContractDaysRemaining >= 0 && actualDays > emp.ContractDaysRemaining)
            {
                actualDays = Math.Max(1, emp.ContractDaysRemaining);
            }
            res.ActualDays = actualDays;

            float retailMarkup = WildeDispatchEconomy.RetailMarkup;
            float mult = 1.0f + retailMarkup;
            var notes = new List<string>();
            if (retailMarkup != 0f)
                notes.Add(WildeText.Get("wilde_quote_difficulty_markup", retailMarkup.ToString("+0%;-0%")));
            var empTags = emp.Tags ?? new List<string>();

            if (buyerLikedTags != null)
            {
                foreach (var t in buyerLikedTags)
                {
                    if (WildeDimensionConfig.DoesEmployeeMatchPreferredTag(empTags, t))
                    {
                        WildeEmployeeGrowthService.RecordMatch(res.MatchedDimensionIds, t);
                        float bonus = GetEffectiveTagLikedBonus(t);
                        mult += bonus;
                        notes.Add(WildeText.Get("wilde_quote_like", WildeClientOperationsService.GetTagDisplayName(t), bonus));
                    }
                }
            }
            if (buyerDislikedTags != null)
            {
                foreach (var t in buyerDislikedTags)
                {
                    if (WildeTagCollection.ContainsNonEmptyIgnoreCase(empTags, t))
                    {
                        float penalty = GetEffectiveTagDislikedPenalty(t);
                        mult += penalty;
                        notes.Add(WildeText.Get("wilde_quote_dislike", WildeClientOperationsService.GetTagDisplayName(t), penalty));
                    }
                }
            }

            if (!mechanical && emp.VisualTier == EmployeeVisualTier.Green_Comfort)
            {
                mult += bal.PricingAndEconomy.ComfortPriceBonus;
                notes.Add(WildeText.Get("wilde_quote_comfort", bal.PricingAndEconomy.ComfortPriceBonus));
            }
            if (!mechanical && emp.HasInsomniaDebuff)
            {
                mult += bal.LifeSupport.InsomniaPricePenalty;
                notes.Add(WildeText.Get("wilde_quote_insomnia", bal.LifeSupport.InsomniaPricePenalty));
            }
            if (!mechanical && emp.HealthConditions != null && emp.HealthConditions.Contains(HealthConditionType.BodyDiscomfort))
            {
                float waterPen = -Mathf.Abs(bal.LifeSupport.BodyDiscomfortPricePenalty);
                mult += waterPen;
                notes.Add($"{WildeText.Get("wilde_dossier_body_discomfort")}{waterPen:P0}");
            }
            int hungerThirstThreshold = Mathf.Clamp(bal.LifeSupport.HungerThirstDiscomfortThresholdPct, 1, 100);
            if (!mechanical && (emp.HungerValue < hungerThirstThreshold || emp.HydrationValue < hungerThirstThreshold))
            {
                mult += bal.PricingAndEconomy.MildHungerOrThirstPricePenalty;
                notes.Add(WildeText.Get("wilde_quote_hunger", bal.PricingAndEconomy.MildHungerOrThirstPricePenalty));
            }
            if (!mechanical && emp.HasSentinelSyndrome && emp.SentinelSafeDaysRemaining <= 0)
            {
                mult += bal.PricingAndEconomy.SentinelOverduePricePenalty;
                notes.Add(WildeText.Get("wilde_quote_sentinel", bal.PricingAndEconomy.SentinelOverduePricePenalty));
            }

            float minMult = Mathf.Max(0.05f, bal.PricingAndEconomy.MinPriceMultiplier);
            mult = Mathf.Max(minMult, mult);

            // 四段式计价：L1 统一基础日薪 × 单位倍率 × 客群与 Tag 乘区 + 外部子 Mod 附加费
            int baseDaily = WildeDispatchEconomy.GetPermanentDailyPrice(emp);
            float unitMult = WildeDispatchEconomy.GetDispatchPriceMultiplier(emp);

            // 预留 ITradeAndTagBridge 外部乘区与附加费接口（如 L2 处女首日/玩具携带加成）
            int externalFlat = 0;
            if (ModEntry.DispatchRegistry != null)
            {
                foreach (var bridge in ModEntry.DispatchRegistry.TradeBridges)
                {
                    if (bridge == null) continue;
                    mult += bridge.GetPriceMultiplierBonus(emp, null, notes);
                    externalFlat += bridge.GetFlatSurcharge(emp, containerItem, null, notes);
                }
            }

            mult = Mathf.Max(minMult, mult);
            int dailyPrice = Mathf.Max(1, Mathf.RoundToInt(baseDaily * unitMult * mult * WildeLaborMarket.Premium));
            res.DailyPrice = dailyPrice;
            res.VirginFirstDayBonus = externalFlat;
            res.TotalPrice = dailyPrice * actualDays + externalFlat;

            if (actualDays < res.RequestedDays)
            {
                notes.Add(WildeText.Get("wilde_quote_prorated", actualDays, res.RequestedDays));
            }

            res.BreakdownText = notes.Count > 0 ? string.Join(WildeText.Get("wilde_quote_separator"), notes) : WildeText.Get("wilde_quote_base");
            return res;
        }

        public static bool StartDeployment(
            EmployeeContainerData emp,
            GameItem containerItem,
            DeploymentQuoteResult quote,
            bool buyerRiskFlag,
            out string feedback,
            bool handledByNativeTrade = false,
            int nativeFinalPrice = -1,
            string buyerFaction = "FACTION_LOWER_LEVEL")
        {
            if (emp == null || quote == null || quote.IsRejected || emp.IsDeployed || EmployeeUnitAvailability.IsSuspended(emp))
            {
                feedback = quote?.RejectReason ?? WildeText.Get("wilde_reason_unavailable");
                return false;
            }

            bool mechanical = EmployeeUnitAvailability.IsNonBiological(emp);
            DeploymentRecord record = null;
            if (mechanical && !WildeUnitDeploymentService.Begin(emp, containerItem, handledByNativeTrade, out record))
            {
                feedback = WildeText.Get("wilde_reason_unavailable");
                return false;
            }

            var snapshots = new List<InternalSlotItemSnapshot>();
            bool hasForgery = false;
            if (!mechanical && containerItem != null)
            {
                foreach (var it in WildeEmployeeContainerService.GetAllInnerItems(containerItem))
                {
                    if (it == null) continue;
                    if (it.IsTag(WildeItemIds.TagForgeryItem)) hasForgery = true;
                    WildeEmployeeContainerService.TryGetItemEquipmentSlot(containerItem, it, out string eqSlot);
                    int dur = !string.IsNullOrEmpty(eqSlot) ? WildeEquipmentTagService.GetItemDurability(it) : -1;
                    snapshots.Add(new InternalSlotItemSnapshot
                    {
                        ItemId = it.identifier ?? string.Empty,
                        StackCount = Math.Max(1, it.unitCount),
                        EquipSlot = eqSlot ?? string.Empty,
                        EquipmentDurability = dur
                    });
                }
            }

            int paidTotal = nativeFinalPrice > 0 ? nativeFinalPrice : quote.TotalPrice;

            emp.InternalGridItems = snapshots;
            emp.IsDeployed = true;
            emp.RestedWithoutFatigueYesterday = false;
            string resolvedFaction = string.IsNullOrEmpty(buyerFaction) ? "FACTION_LOWER_LEVEL" : buyerFaction;
            emp.LastDeploymentFaction = resolvedFaction;

            record ??= new DeploymentRecord { DeploymentId = WildeUnitDeploymentService.NewId(), EmployeeId = emp.EmployeeId };
            record.ContainerSnapshotJson = JsonConvert.SerializeObject(snapshots);
            record.DaysTotal = quote.ActualDays;
            record.DaysRemaining = quote.ActualDays;
            record.DailyAgreedPrice = quote.DailyPrice;
            record.TotalPaidAmount = paidTotal;
            record.BuyerRiskFlag = buyerRiskFlag;
            record.MatchedDimensionIds = new List<string>(quote.MatchedDimensionIds);
            record.BuyerFaction = resolvedFaction;
            record.HasForgeryItems = hasForgery;
            record.VirginFirstDayApplied = quote.VirginFirstDayBonus > 0;

            WildeSaveRepository.Current.Deployments.Add(record);

            // 无论原生交易还是手动调用，内部物品已存入快照；统一安全销毁并注销 UiBindings（配合 SoldItem.TrackItem Prefix 避免进入原版已售区产生幽灵对象）
            if (containerItem != null)
            {
                SafeDestroyEmployeeContainer(containerItem);
            }

            if (!handledByNativeTrade)
            {
                ModHelper.AddCredit(paidTotal, true);
            }

            WildeSaveRepository.MarkDirty();
            WildeLifeSupportService.RefreshAllDispenserVisuals();

            string dealBase = WildeText.Get("wilde_notify_deal_done", emp.DisplayName, quote.ActualDays, paidTotal);
            feedback = string.IsNullOrEmpty(quote.BreakdownText)
                ? dealBase
                : $"{dealBase}（{quote.BreakdownText}）";
            if (PlayerStore.HasInstance) PlayerStore.Instance.AddNightLog($"{WildeText.Get("wilde_brief_prefix")} {feedback}", "#145046");
            return true;
        }

        internal static bool TryEvacuate(WildeSaveState save, EmployeeContainerData emp, DeploymentRecord rec, float roll)
        {
            if (!rec.BuyerRiskFlag || roll >= WildeBalanceConfig.Current.Operations.RiskBuyerDailyDeathChance ||
                emp.VisualTier == EmployeeVisualTier.Grey_Dead) return false;
            var beacon = emp.InternalGridItems?.Find(s => s?.ItemId == WildeItemIds.EvacBeacon && s.StackCount > 0);
            if (beacon == null) return false;
            if (--beacon.StackCount == 0) emp.InternalGridItems.Remove(beacon);
            emp.HealthConditions ??= new List<HealthConditionType>();
            if (!emp.HealthConditions.Contains(HealthConditionType.Injured)) emp.HealthConditions.Add(HealthConditionType.Injured);
            emp.PendingReturnTip = 0;
            emp.LastDeploymentFaction = rec.BuyerFaction;
            rec.DaysRemaining = 0;
            WildeUnitDeploymentService.QueueReturn(save, emp, rec);
            WildeDailyBriefing.AddLine(WildeText.Get("wilde_beacon_rescued", emp.DisplayName));
            return true;
        }

        public static string RunPhase1DeployedSettlement() =>
            RunPhase1DeployedSettlementForDay(VanillaSecurityBridge.GetCurrentDay());

        internal static string RunPhase1DeployedSettlementForDay(int day)
        {
            var save = WildeSaveRepository.Current;
            if (save.Deployments.Count == 0) return string.Empty;

            var bal = WildeBalanceConfig.Current;
            float relicReduction = WildeStarterAndSanyeService.GetGlobalRelicDefectionReduction();
            var toRemove = new List<DeploymentRecord>();
            var returnedNames = new List<string>();
            int defectedCount = 0;

            foreach (var rec in new List<DeploymentRecord>(save.Deployments))
            {
                if (rec == null || !save.Employees.TryGetValue(rec.EmployeeId, out var emp) || emp == null)
                {
                    toRemove.Add(rec);
                    continue;
                }

                if (EmployeeUnitAvailability.IsSuspended(emp)) continue;
                var decision = WildeUnitDeploymentService.BeforeNight(emp, rec, day);
                if (decision == UnitDispatchNightDecision.Defer) continue;
                if (decision == UnitDispatchNightDecision.ReturnEarly)
                {
                    WildeUnitDeploymentService.QueueEarlyReturn(save, emp, rec);
                    returnedNames.Add(emp.DisplayName);
                    toRemove.Add(rec);
                    continue;
                }
                rec.DaysRemaining--;

                // L1-1：持久型穿戴装备外派每夜消耗 1 点耐久（归零触发 PendingBreak，不中断当次外派）
                if (emp.InternalGridItems != null && emp.VisualTier != EmployeeVisualTier.Grey_Dead)
                {
                    for (int ei = 0; ei < emp.InternalGridItems.Count; ei++)
                    {
                        var snap = emp.InternalGridItems[ei];
                        if (snap == null || string.IsNullOrEmpty(snap.EquipSlot)) continue;
                        if (WildeEquipmentConfig.TryGetEquipment(snap.ItemId, out var eqCfg) &&
                            eqCfg != null && eqCfg.IsDurable && snap.EquipmentDurability > 0)
                        {
                            snap.EquipmentDurability = Math.Max(0, snap.EquipmentDurability - 1);
                        }
                    }
                }

                if (!emp.IsNeverDefect && emp.Satisfaction < bal.SatisfactionAndDefection.DefectionThreshold)
                {
                    float chance = ComputeDailyDefectionChance(emp.Satisfaction, relicReduction);
                    if (UnityEngine.Random.value < chance)
                    {
                        defectedCount++;
                        emp.PendingReturnTip = 0;
                        int fraudAmount = Math.Max(0, rec.DaysRemaining) * rec.DailyAgreedPrice;
                        ApplyReputationPenalty(bal.ReputationPenalties.DeployedDefection, WildeText.Get("wilde_rep_away_defection", emp.DisplayName));
                        WildeHumanMod.Api.VanillaSecurityBridge.CommitCrime("FRAUD", fraudAmount);
                        WildeDailyBriefing.AddLine(
                            WildeText.Get("wilde_brief_defection", emp.DisplayName, fraudAmount),
                            0,
                            -bal.ReputationPenalties.DeployedDefection
                        );
                        save.Employees.Remove(emp.EmployeeId);
                        save.PriorityList.Remove(emp.EmployeeId);
                        toRemove.Add(rec);
                        continue;
                    }
                }

                float riskRoll = rec.BuyerRiskFlag ? UnityEngine.Random.value : 1f;
                if (rec.BuyerRiskFlag && riskRoll < bal.Operations.RiskBuyerDailyDeathChance)
                {
                    if (TryEvacuate(save, emp, rec, riskRoll))
                    {
                        toRemove.Add(rec);
                        continue;
                    }
                    emp.VisualTier = EmployeeVisualTier.Grey_Dead;
                    emp.LastDeploymentFaction = rec.BuyerFaction;
                    emp.PendingReturnTip = 0;
                    // 保持 IsDeployed=true 直到归还交接完成，避免未到店前计入在库
                    WildeStarterAndSanyeService.DropSanyeRelicIfEligible(emp);
                    returnedNames.Add(WildeText.Get("wilde_roster_deceased", emp.DisplayName));
                    WildeUnitDeploymentService.QueueReturn(save, emp, rec);
                    toRemove.Add(rec);
                    continue;
                }

                if (emp.HasSentinelSyndrome && emp.VisualTier != EmployeeVisualTier.Grey_Dead)
                {
                    emp.SentinelSafeDaysRemaining--;
                    if (emp.SentinelSafeDaysRemaining <= 0)
                    {
                        var greenNeedle = emp.InternalGridItems?.Find(x => x.ItemId == WildeItemIds.VanillaImmunivaxInjector);
                        if (greenNeedle != null)
                        {
                            emp.InternalGridItems.Remove(greenNeedle);
                            emp.SentinelSafeDaysRemaining = Math.Max(1, bal.SentinelSyndrome.SafePeriodDays);
                            emp.HealthConditions.Remove(HealthConditionType.SentinelSyndrome);
                        }
                        else
                        {
                            emp.SentinelIrreversibleDamage += WildeStarterAndSanyeService.SentinelDailyIrreversibleDamage;
                            if (emp.SentinelIrreversibleDamage >= WildeStarterAndSanyeService.SentinelLethalDamageThreshold)
                            {
                                emp.VisualTier = EmployeeVisualTier.Grey_Dead;
                                WildeStarterAndSanyeService.DropSanyeRelicIfEligible(emp);
                            }
                        }
                    }
                }

                if (rec.DaysRemaining <= 0)
                {
                    emp.LastDeploymentFaction = rec.BuyerFaction;
                    emp.FatigueDaysRemaining += WildeDispatchEconomy.GetReturnFatigue(emp, rec.DaysTotal);
                    emp.AntiFatigueDosesThisCycle = 0;
                    WildeEmployeeGrowthService.Grow(emp, rec, UnityEngine.Random.Range);
                    SettleDeployedConsumablesAndForgery(emp, rec);
                    returnedNames.Add(emp.VisualTier == EmployeeVisualTier.Grey_Dead ? WildeText.Get("wilde_roster_deceased", emp.DisplayName) : emp.DisplayName);

                    // R2-3：小费只掷暂存，次晨归还代表到店交接时即时 AddCredit + 台词播报
                    int tip = (emp.VisualTier == EmployeeVisualTier.Grey_Dead || rec.CancelSettlementBonus)
                        ? 0
                        : WildeLaborMarket.Tip(RollFactionTip(rec.BuyerFaction, bal.Operations));
                    if (tip > 0)
                    {
                        emp.PendingReturnTip = Math.Max(0, emp.PendingReturnTip) + tip;
                    }
                    else if (rec.CancelSettlementBonus)
                    {
                        WildeDailyBriefing.AddLine(
                            WildeText.Get("wilde_brief_tip_cancelled", emp.DisplayName, GetFactionLabel(rec.BuyerFaction))
                        );
                    }

                    if (rec.PendingByproducts != null && rec.PendingByproducts.Count > 0)
                    {
                        foreach (var bpId in rec.PendingByproducts)
                        {
                            if (string.IsNullOrEmpty(bpId)) continue;
                            emp.InternalGridItems ??= new List<InternalSlotItemSnapshot>();
                            emp.InternalGridItems.Add(new InternalSlotItemSnapshot { ItemId = bpId, StackCount = 1 });
                        }
                    }

                    WildeUnitDeploymentService.QueueReturn(save, emp, rec);
                    toRemove.Add(rec);
                }
            }

            foreach (var r in toRemove) save.Deployments.Remove(r);
            WildeSaveRepository.MarkDirty();
            if (returnedNames.Count == 0 && defectedCount == 0)
            {
                return string.Empty;
            }
            return returnedNames.Count > 0
                ? WildeText.Get("wilde_brief_returned_list", string.Join(WildeText.Get("wilde_roster_separator"), returnedNames), returnedNames.Count)
                : string.Empty;
        }

        private static void SettleDeployedConsumablesAndForgery(EmployeeContainerData emp, DeploymentRecord rec)
        {
            if (emp.InternalGridItems == null) return;
            var remaining = new List<InternalSlotItemSnapshot>();

            foreach (var snap in emp.InternalGridItems)
            {
                if (snap == null || string.IsNullOrEmpty(snap.ItemId)) continue;

                // L1 自带人类合法日用品与药品在外派期间正常消耗；其余子 Mod 携带物默认无副作用完整保留
                if (snap.ItemId == WildeItemIds.VanillaPackCondom ||
                    snap.ItemId == WildeItemIds.VanillaBirthControlPill ||
                    snap.ItemId == WildeItemIds.VanillaToothpaste ||
                    snap.ItemId == WildeItemIds.VanillaToiletPaper)
                {
                    continue;
                }

                // L1-1 装备双生命周期结算：一次性完成即销毁；持久型耐久归零→归还后报废销毁
                if (!string.IsNullOrEmpty(snap.EquipSlot) &&
                    WildeEquipmentConfig.TryGetEquipment(snap.ItemId, out var eqCfg) &&
                    eqCfg != null)
                {
                    string eqName = WildeText.HasKey(eqCfg.DisplayNameKey) ? WildeText.Get(eqCfg.DisplayNameKey) : eqCfg.Identifier;
                    if (eqCfg.IsOneShot)
                    {
                        WildeDailyBriefing.AddLine(WildeText.Get("wilde_brief_equip_consumed", emp.DisplayName, eqName));
                        continue;
                    }
                    if (eqCfg.IsDurable && snap.EquipmentDurability <= 0)
                    {
                        WildeDailyBriefing.AddLine(WildeText.Get("wilde_brief_equip_broken", emp.DisplayName, eqName));
                        continue;
                    }
                }

                remaining.Add(snap);
            }

            emp.InternalGridItems = remaining;
        }

        private static int RollFactionTip(string faction, OperationsBalance ops)
        {
            if (ops == null) return 0;
            if (string.Equals(faction, "FACTION_UPPER_LEVEL", StringComparison.OrdinalIgnoreCase))
            {
                return UnityEngine.Random.Range(ops.TipUpperFactionMin, Math.Max(ops.TipUpperFactionMin, ops.TipUpperFactionMax) + 1);
            }
            if (string.Equals(faction, "FACTION_BLACK_MARKET", StringComparison.OrdinalIgnoreCase))
            {
                return UnityEngine.Random.Range(ops.TipBlackMarketMin, Math.Max(ops.TipBlackMarketMin, ops.TipBlackMarketMax) + 1);
            }
            return UnityEngine.Random.Range(ops.TipLowerFactionMin, Math.Max(ops.TipLowerFactionMin, ops.TipLowerFactionMax) + 1);
        }

        public static string GetFactionLabel(string faction)
        {
            if (string.Equals(faction, "FACTION_UPPER_LEVEL", StringComparison.OrdinalIgnoreCase)) return WildeText.Get("wilde_faction_upper");
            if (string.Equals(faction, "FACTION_BLACK_MARKET", StringComparison.OrdinalIgnoreCase)) return WildeText.Get("wilde_faction_market");
            if (string.Equals(faction, "FACTION_REVOLUTION", StringComparison.OrdinalIgnoreCase)) return WildeText.Get("wilde_faction_revolution");
            return WildeText.Get("wilde_faction_lower");
        }

        /// <summary>
        /// 确定性跨日 5 步结算管线（Strict Nightly Pipeline + 日报聚合）
        /// 1. 维生与能耗 -> 2. 状态与损耗衰减 -> 3. 外派事件与副产物 -> 4. 归还/5种退场与风控 -> 5. 固定开支钩子（L1 不每晚扣房租）
        /// </summary>
        internal static bool TryBeginNightlyPipeline(WildeSaveState state, int day)
        {
            if (day < 0) return true;
            if (state.LastNightlyPipelineDay == day) return false;
            // Reserve before dispatching hooks so a nested callback cannot settle the same day.
            state.LastNightlyPipelineDay = day;
            WildeSaveRepository.MarkDirty();
            return true;
        }

        public static string RunDeterministicNightlyPipeline()
        {
            if (!TryBeginNightlyPipeline(WildeSaveRepository.Current, VanillaSecurityBridge.GetCurrentDay()))
                return string.Empty;
            WildeDailyBriefing.BeginNightlyReport();
            var hookLogs = new List<string>();
            var hooks = ModEntry.DispatchRegistry?.LifeCycleHooks;

            // Step 1: 维生与能耗结算（人类食水/床位；子 Mod 单位走自定义通道）
            RunNightlyStep(1, WildeLifeSupportService.RunCabinets);
            RunNightlyStep(1, () =>
            {
                string s1 = WildeLifeSupportService.RunNightlyLifeSupportAndBeds();
                if (!string.IsNullOrEmpty(s1)) WildeDailyBriefing.AddLine(s1);
                if (hooks != null)
                {
                    foreach (var h in hooks) { try { h?.OnNightlyStep1_Maintenance(hookLogs); } catch { } }
                }
            });

            // Step 2: 状态与损耗衰减（哨兵综合征 + 槽位磨损）
            RunNightlyStep(2, () =>
            {
                string s2 = WildeStarterAndSanyeService.ProcessDailySentinelSyndrome();
                if (!string.IsNullOrEmpty(s2) && s2 != WildeText.Get("wilde_sentinel_none")) WildeDailyBriefing.AddLine(s2);
                if (hooks != null)
                {
                    var save = WildeSaveRepository.Current;
                    foreach (var kv in save.Employees)
                    {
                        var emp = kv.Value;
                        if (emp == null || emp.VisualTier == WildeHumanMod.Data.EmployeeVisualTier.Grey_Dead ||
                            EmployeeUnitAvailability.IsSuspended(emp)) continue;
                        if (ModEntry.DispatchRegistry != null)
                        {
                            ModEntry.DispatchRegistry.TryGetUnitType(emp.UnitTypeId, out var typeDef);
                            foreach (var sp in ModEntry.DispatchRegistry.SlotProviders)
                            {
                                if (sp != null && sp.AppliesTo(emp, typeDef))
                                {
                                    try { sp.OnNightlyWearAndTear(emp, emp.InternalGridItems, hookLogs); } catch { }
                                }
                            }
                        }
                    }
                    foreach (var h in hooks) { try { h?.OnNightlyStep2_DecayAndWear(hookLogs); } catch { } }
                }
            });

            // Step 3: 外派事件与副产物（在途结算、阵营小费/副产物）
            RunNightlyStep(3, () =>
            {
                string s3 = RunPhase1DeployedSettlement();
                if (!string.IsNullOrEmpty(s3)) WildeDailyBriefing.AddLine(s3);
                if (hooks != null)
                {
                    foreach (var h in hooks) { try { h?.OnNightlyStep3_DeploymentEvents(hookLogs); } catch { } }
                }
            });

            // Step 4: 归还、5 种退场与风控清算
            RunNightlyStep(4, () =>
            {
                string s4 = RunPhase2DeathDefectionAndContracts();
                if (!string.IsNullOrEmpty(s4)) WildeDailyBriefing.AddLine(s4);
                if (hooks != null)
                {
                    foreach (var h in hooks) { try { h?.OnNightlyStep4_ReturnsAndExits(hookLogs); } catch { } }
                }
            });

            // Step 5: 固定开支钩子（L1 房租已整合入周租，此处仅向子 Mod 暴露维护费钩子）
            if (hooks != null)
            {
                foreach (var h in hooks) { try { h?.OnNightlyStep5_FixedExpenses(hookLogs); } catch { } }
            }

            // Finish today's returns at today's rate before rolling the next trading day.
            WildeLaborMarket.Tick(WildeSaveRepository.Current, () => UnityEngine.Random.value, UnityEngine.Random.Range);
            foreach (var l in hookLogs) WildeDailyBriefing.AddLine(l);
            return WildeDailyBriefing.FlushToNightLog();
        }

        private static void RunNightlyStep(int step, Action run)
        {
            try { run(); }
            catch (Exception ex)
            {
                Debug.LogError($"[{ModEntry.ModDisplayName}] Nightly settlement step {step} failed: {ex}");
            }
        }

        /// <summary>
        /// 统一 5 种退场执行器（辞退/死亡/叛逃/治安官没收/外派失踪），并按退场类型条件过滤返还物品
        /// </summary>
        public static string ExecuteUnitExit(string empId, WildeHumanMod.Api.ExitOutcomeType exitType, int repPenalty = 0)
        {
            var save = WildeSaveRepository.Current;
            if (!save.Employees.TryGetValue(empId, out var emp) || emp == null) return WildeText.Get("wilde_reason_not_found");
            if (EmployeeUnitAvailability.IsSuspended(emp)) return WildeText.Get("wilde_reason_unavailable");

            if (repPenalty > 0) ApplyReputationPenalty(repPenalty, $"{exitType}({emp.DisplayName})");

            var inStore = WildeLifeSupportService.ScanInStoreLivingEmployeeContainers();
            inStore.TryGetValue(empId, out var container);

            // 按退场类型条件过滤返还随身物资（直接退回前台柜台，不再生成塑料袋）
            if (exitType == WildeHumanMod.Api.ExitOutcomeType.Dismissed ||
                exitType == WildeHumanMod.Api.ExitOutcomeType.Confiscated)
            {
                FilterAndReturnItemsToCounter(emp, container, exitType);
            }
            else if (exitType == WildeHumanMod.Api.ExitOutcomeType.Defected ||
                     exitType == WildeHumanMod.Api.ExitOutcomeType.Missing)
            {
                // 叛逃/失踪：安全销毁容器及内部全部物品
                SafeDestroyEmployeeContainer(container);
            }

            if (exitType == WildeHumanMod.Api.ExitOutcomeType.Dead)
            {
                emp.VisualTier = EmployeeVisualTier.Grey_Dead;
                emp.IsDeployed = false;
                emp.PendingReturnTip = 0;
                WildeStarterAndSanyeService.DropSanyeRelicIfEligible(emp, container);
                if (container != null) WildeEmployeeContainerService.RefreshContainerLayoutAndVisuals(container);
            }
            else
            {
                if (exitType == WildeHumanMod.Api.ExitOutcomeType.Dismissed)
                {
                    WildeStarterAndSanyeService.DropSanyeRelicIfEligible(emp, container);
                }
                save.Employees.Remove(empId);
                save.PriorityList.Remove(empId);
                save.PendingReturns.Remove(empId);
                save.PendingUnitDispatchReturns.Remove(empId);
                save.PendingRenewals.Remove(empId);
                save.Deployments.RemoveAll(d => d != null && string.Equals(d.EmployeeId, empId, StringComparison.OrdinalIgnoreCase));
            }

            WildeSaveRepository.MarkDirty();
            WildeLifeSupportService.RefreshAllDispenserVisuals();
            WildeClientOperationsService.DismissRenewalClientIfActive(empId);
            string msg = WildeText.Get("wilde_roster_exit", emp.DisplayName, exitType, repPenalty > 0 ? $"-{repPenalty}" : "0");
            WildeDailyBriefing.AddLine(msg, 0, -repPenalty);
            return msg;
        }

        private static void FilterAndReturnItemsToCounter(EmployeeContainerData emp, GameItem container, WildeHumanMod.Api.ExitOutcomeType exitType)
        {
            if (container == null) return;
            var innerItems = WildeEmployeeContainerService.GetAllInnerItems(container);
            var hooks = ModEntry.DispatchRegistry?.LifeCycleHooks;

            if (innerItems.Count > 0)
            {
                foreach (var it in innerItems)
                {
                    if (it == null) continue;
                    bool keep = true;
                    if (exitType == WildeHumanMod.Api.ExitOutcomeType.Confiscated &&
                        WildeHumanMod.Api.VanillaSecurityBridge.IsContrabandItem(it))
                    {
                        keep = false;
                    }
                    if (keep && hooks != null)
                    {
                        foreach (var h in hooks)
                        {
                            if (h != null && !h.ShouldKeepItemOnExit(emp, exitType, it))
                            {
                                keep = false;
                                break;
                            }
                        }
                    }

                    try { it.parentInventory?.Expel(it); } catch { }
                    if (!keep)
                    {
                        try { it.Destroy(); } catch { }
                    }
                    else
                    {
                        try
                        {
                            ModHelper.SetItemOwnerShip(it, true);
                            WildeDailyBriefing.MoveItemWithOverflowFallback(it, null);
                        }
                        catch { }
                    }
                }
            }

            SafeDestroyEmployeeContainer(container);
        }

        /// <summary>
        /// 安全移除并销毁员工容器（规避隐藏仓/未渲染窗口中 Expel 触发 TreeNodeRender.SetParent 空引用）
        /// </summary>
        private static void SafeDestroyEmployeeContainer(GameItem container)
        {
            WildeEmployeeContainerService.UnbindAndSafeDestroyContainer(container);
        }

        /// <summary>
        /// 读档数据自愈：若存在“标记外派中但既无外派记录也不在待归还队列”的孤儿员工，自动排入待归还队列找回
        /// </summary>
        public static int ReconcileOrphanedDeploymentsOnLoad()
        {
            var save = WildeSaveRepository.Current;
            if (save == null) return 0;
            save.EnsureCollectionsNonNull();

            var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in save.Deployments)
            {
                if (d != null && !string.IsNullOrEmpty(d.EmployeeId)) activeIds.Add(d.EmployeeId);
            }

            int recovered = 0;
            foreach (var kv in save.Employees)
            {
                var emp = kv.Value;
                if (emp == null || !emp.IsDeployed || EmployeeUnitAvailability.IsSuspended(emp)) continue;
                if (activeIds.Contains(emp.EmployeeId)) continue;
                if (!save.PendingReturns.Contains(emp.EmployeeId))
                {
                    save.PendingReturns.Add(emp.EmployeeId);
                    recovered++;
                }
            }

            if (recovered > 0)
            {
                WildeSaveRepository.MarkDirty();
                Debug.Log($"[{ModEntry.ModDisplayName}] 存档自愈：发现 {recovered} 名无在途记录的外派员工，已自动排入待归还队列。");
            }
            return recovered;
        }

        public static string RunPhase2DeathDefectionAndContracts()
        {
            var save = WildeSaveRepository.Current;
            var bal = WildeBalanceConfig.Current;
            float relicReduction = WildeStarterAndSanyeService.GetGlobalRelicDefectionReduction();
            var inStoreContainers = WildeLifeSupportService.ScanInStoreLivingEmployeeContainers();

            var neglectDeathNames = new List<string>();
            var inStoreDefectNames = new List<string>();
            var renewalNames = new List<string>();

            foreach (var empId in new List<string>(save.PriorityList))
            {
                if (!save.Employees.TryGetValue(empId, out var emp) || emp == null) continue;
                if (emp.VisualTier == EmployeeVisualTier.Grey_Dead || EmployeeUnitAvailability.IsSuspended(emp)) continue;

                inStoreContainers.TryGetValue(empId, out var containerItem);

                if (!emp.IsDeployed)
                {
                    if ((emp.HungerValue <= 0 || emp.HydrationValue <= 0) && emp.Satisfaction <= 0)
                    {
                        emp.VisualTier = EmployeeVisualTier.Grey_Dead;
                        emp.PendingReturnTip = 0;
                        neglectDeathNames.Add(emp.DisplayName);
                        ApplyReputationPenalty(bal.ReputationPenalties.NeglectDeathInStore, WildeText.Get("wilde_rep_neglect", emp.DisplayName));
                        WildeStarterAndSanyeService.DropSanyeRelicIfEligible(emp, containerItem);
                        if (containerItem != null) WildeEmployeeContainerService.RefreshContainerLayoutAndVisuals(containerItem);
                        continue;
                    }

                    if (!emp.IsNeverDefect && emp.Satisfaction < bal.SatisfactionAndDefection.DefectionThreshold)
                    {
                        if (UnityEngine.Random.value < ComputeDailyDefectionChance(emp.Satisfaction, relicReduction))
                        {
                            emp.PendingReturnTip = 0;
                            inStoreDefectNames.Add(emp.DisplayName);
                            ApplyReputationPenalty(bal.ReputationPenalties.InStoreDefection, WildeText.Get("wilde_rep_desert", emp.DisplayName));
                            SafeDestroyEmployeeContainer(containerItem);
                            save.Employees.Remove(empId);
                            save.PriorityList.Remove(empId);
                            continue;
                        }
                    }
                }

                if (emp.ContractDaysRemaining > 0)
                {
                    emp.ContractDaysRemaining--;
                    if (emp.ContractDaysRemaining == 0 && !save.PendingRenewals.Contains(empId))
                    {
                        save.PendingRenewals.Add(empId);
                        renewalNames.Add(emp.DisplayName);
                    }
                }
            }

            WildeSaveRepository.MarkDirty();
            var parts = new List<string>(3);
            if (neglectDeathNames.Count > 0)
            {
                parts.Add(WildeText.Get("wilde_brief_neglect_deaths", string.Join(WildeText.Get("wilde_roster_separator"), neglectDeathNames), neglectDeathNames.Count));
            }
            if (inStoreDefectNames.Count > 0)
            {
                parts.Add(WildeText.Get("wilde_brief_instore_defections", string.Join(WildeText.Get("wilde_roster_separator"), inStoreDefectNames), inStoreDefectNames.Count));
            }
            if (renewalNames.Count > 0)
            {
                parts.Add(WildeText.Get("wilde_brief_renewals_due", string.Join(WildeText.Get("wilde_roster_separator"), renewalNames), renewalNames.Count));
            }
            return parts.Count > 0 ? string.Join(WildeText.Get("wilde_brief_separator"), parts) : string.Empty;
        }

        public static float ComputeDailyDefectionChance(int satisfaction, float relicReduction)
        {
            var cfg = WildeBalanceConfig.Current.SatisfactionAndDefection;
            float baseChance = satisfaction >= 20
                ? cfg.DefectionDailyChanceTier20To29
                : (satisfaction >= 10 ? cfg.DefectionDailyChanceTier10To19 : cfg.DefectionDailyChanceTier1To9);
            return Mathf.Max(0f, baseChance - relicReduction);
        }

        public static string DismissEmployeeEarly(string empId)
        {
            var save = WildeSaveRepository.Current;
            if (!save.Employees.TryGetValue(empId, out var emp) || emp == null) return WildeText.Get("wilde_reason_not_found");
            if (emp.IsDeployed) return WildeText.Get("wilde_reason_dismiss_away");

            var repCfg = WildeBalanceConfig.Current.ReputationPenalties;
            float scaleDays = Mathf.Max(1f, repCfg.EarlyDismissContractScaleDays);
            int penalty = emp.ContractDaysRemaining < 0
                ? repCfg.EarlyDismissMax
                : Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(repCfg.EarlyDismissMin, repCfg.EarlyDismissMax, emp.ContractDaysRemaining / scaleDays)), repCfg.EarlyDismissMin, repCfg.EarlyDismissMax);

            emp.PendingReturnTip = 0;
            ApplyReputationPenalty(penalty, WildeText.Get("wilde_rep_early_dismissal", emp.DisplayName));
            ReturnRemainingItemsAndDestroyContainer(empId);
            WildeStarterAndSanyeService.DropSanyeRelicIfEligible(emp);

            save.Employees.Remove(empId);
            save.PriorityList.Remove(empId);
            save.PendingRenewals.Remove(empId);
            WildeSaveRepository.MarkDirty();
            WildeLifeSupportService.RefreshAllDispenserVisuals();
            WildeClientOperationsService.DismissRenewalClientIfActive(empId);

            string msg = WildeText.Get("wilde_brief_dismiss_early", emp.DisplayName, penalty);
            if (PlayerStore.HasInstance) PlayerStore.Instance.AddNightLog(msg, "#683813");
            return msg;
        }

        public static string PeacefulEndContract(string empId)
        {
            var save = WildeSaveRepository.Current;
            if (!save.Employees.TryGetValue(empId, out var emp) || emp == null) return WildeText.Get("wilde_reason_not_found");

            emp.PendingReturnTip = 0;
            ReturnRemainingItemsAndDestroyContainer(empId);
            save.Employees.Remove(empId);
            save.PriorityList.Remove(empId);
            save.PendingRenewals.Remove(empId);
            WildeSaveRepository.MarkDirty();
            WildeLifeSupportService.RefreshAllDispenserVisuals();
            WildeClientOperationsService.DismissRenewalClientIfActive(empId);

            string msg = WildeText.Get("wilde_brief_peaceful_end", emp.DisplayName);
            if (PlayerStore.HasInstance) PlayerStore.Instance.AddNightLog(msg, "#204523");
            return msg;
        }

        private static void ReturnRemainingItemsAndDestroyContainer(string empId)
        {
            var inStore = WildeLifeSupportService.ScanInStoreLivingEmployeeContainers();
            if (!inStore.TryGetValue(empId, out var container) || container == null) return;

            var innerItems = WildeEmployeeContainerService.GetAllInnerItems(container);
            foreach (var it in innerItems)
            {
                if (it == null) continue;
                try
                {
                    it.parentInventory?.Expel(it);
                    ModHelper.SetItemOwnerShip(it, true);
                    WildeDailyBriefing.MoveItemWithOverflowFallback(it, null);
                }
                catch { }
            }

            SafeDestroyEmployeeContainer(container);
        }

        /// <summary>
        /// 热拔插防坏档扫描：读档时将已卸载子 Mod 残留的未知单位类型安全降级为人类基底，
        /// 并同步迁移旧别名 Tag、清扫已卸载子 Mod 残留的失效孤儿 Tag（DECISIONS #13 ④）。
        /// </summary>
        public static int RunOrphanUnitTypeSweep()
        {
            var save = WildeSaveRepository.Current;
            var registry = ModEntry.DispatchRegistry;
            if (save == null || registry == null) return 0;

            // 构建当前存活 Tag 全集（含配置表与全部已加载子 Mod 通过 RegisterTag / ITradeAndTagBridge 注入的 Tag）
            var liveTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var td in registry.RegisteredTags)
            {
                if (td != null && !string.IsNullOrEmpty(td.TagId)) liveTags.Add(td.TagId);
            }
            var bridgePool = new List<string>();
            var bridgeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var bridge in registry.TradeBridges)
            {
                bridge?.RegisterTags(bridgePool, bridgeNames);
            }
            foreach (var bt in bridgePool)
            {
                if (!string.IsNullOrEmpty(bt)) liveTags.Add(bt);
            }

            int downgraded = 0;
            int tagsMigrated = 0;
            int orphanTagsRemoved = 0;

            foreach (var kv in save.Employees)
            {
                var emp = kv.Value;
                if (emp == null || EmployeeUnitAvailability.IsSuspended(emp)) continue;
                if (!string.IsNullOrEmpty(emp.UnitTypeId) && !registry.IsUnitTypeLive(emp.UnitTypeId))
                {
                    emp.UnitTypeId = "human";
                    emp.BypassBedLimit = false;
                    emp.UnitPriceMultiplier = 1.0f;
                    downgraded++;
                }

                if (emp.Tags != null && emp.Tags.Count > 0 && liveTags.Count > 0)
                {
                    var cleaned = new List<string>(emp.Tags.Count);
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < emp.Tags.Count; i++)
                    {
                        string raw = emp.Tags[i];
                        if (string.IsNullOrWhiteSpace(raw))
                        {
                            orphanTagsRemoved++;
                            continue;
                        }

                        string resolved = WildeTagPoolConfig.ResolveAlias(raw);
                        if (!string.Equals(resolved, raw, StringComparison.OrdinalIgnoreCase))
                        {
                            tagsMigrated++;
                        }

                        if (!liveTags.Contains(resolved))
                        {
                            orphanTagsRemoved++;
                            continue;
                        }

                        if (seen.Add(resolved))
                        {
                            cleaned.Add(resolved);
                        }
                    }

                    if (cleaned.Count != emp.Tags.Count || tagsMigrated > 0)
                    {
                        emp.Tags = cleaned;
                    }
                }
            }

            if (downgraded > 0 || tagsMigrated > 0 || orphanTagsRemoved > 0)
            {
                WildeSaveRepository.MarkDirty();
                Debug.LogWarning(
                    $"[{ModEntry.ModDisplayName}] 热拔插防坏档清扫完成：单位降级 {downgraded} 名，旧别名 Tag 迁移 {tagsMigrated} 处，已卸载子 Mod 孤儿 Tag 清理 {orphanTagsRemoved} 处。"
                );
            }
            return downgraded + orphanTagsRemoved;
        }

        public static void ApplyReputationPenalty(int amount, string reason, string faction = WildeHumanMod.Api.VanillaSecurityBridge.FactionLower)
        {
            if (amount <= 0) return;
            WildeHumanMod.Api.VanillaSecurityBridge.ModFactionReputation(faction, -amount, notify: true);
            if (WildeModSettings.DebugLogEnabled) Debug.Log($"[{ModEntry.ModDisplayName}] 声望处罚 -{amount}({faction}): {reason}");
        }
    }
}
