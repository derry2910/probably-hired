using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using WildeHumanMod.Api;
using WildeHumanMod.Config;
using WildeHumanMod.Data;
using WildeHumanMod.Employees;
using WildeHumanMod.Items;
using WildeHumanMod.LifeSupport;
using WildeHumanMod.Operations;
using WildeHumanMod.Text;

namespace WildeHumanMod.UI
{
    public partial class WildeDossierPanel
    {
        private void RefreshPortrait(EmployeeContainerData emp, bool isDead)
        {
            Sprite portrait = null;
            if (emp != null)
            {
                WildeEmployeeContainerService.EnsurePortraitKey(emp);
                portrait = LaborDispatchRegistry.ResolveVisualSprite(emp.PortraitKey, emp.SourceModId);
            }

            if (portrait == null)
            {
                Sprite sil = LoadUiSprite("wilde_dossier_silhouette");
                _portraitImg.image.sprite = sil;
                _portraitImg.image.color = Color.white;
                _portraitImg.image.enabled = sil != null;
                MachineryStyle.Place(_portraitImg, 0, 0, 56, 64);
                return;
            }

            _portraitImg.image.sprite = portrait;
            _portraitImg.image.color = isDead ? ColDeadPortraitTint : Color.white;
            _portraitImg.image.enabled = true;

            float pw = portrait.rect.width;
            float ph = portrait.rect.height;
            if (pw <= 0f || ph <= 0f)
            {
                MachineryStyle.Place(_portraitImg, 0, 0, 56, 64);
                return;
            }

            // L1-PF 世界尺度归一化取景（替代固定 0.72× 原始像素缩放）：
            // 以 72 UI px / 世界单位归一化任意 PPU 的高清美化包与自定义立绘，再以 cover 下限防止小图/异常 PPU 露底。
            float ppu = portrait.pixelsPerUnit > 0f ? portrait.pixelsPerUnit : 100f;
            float scale = 72f / ppu;
            scale = Mathf.Max(scale, 56f / pw, 64f / ph);
            int scaledW = Mathf.Max(56, Mathf.RoundToInt(pw * scale));
            int scaledH = Mathf.Max(64, Mathf.RoundToInt(ph * scale));
            _portraitImg.rectTransform.sizeDelta = new Vector2(scaledW, scaledH);

            var resolved = ResolvePortraitHeadAnchor(portrait, emp?.PortraitKey, ppu);
            Vector2 headAnchor = resolved.Anchor;
            int ax = Mathf.RoundToInt(28f - headAnchor.x * scale);
            int ay = Mathf.RoundToInt(headAnchor.y * scale - 5f);
            // 防越界露底边：确保立绘四周始终填满 56×64 视口不留空隙
            ax = Mathf.Clamp(ax, 56 - scaledW, 0);
            ay = Mathf.Clamp(ay, 0, Math.Max(0, scaledH - 64));
            _portraitImg.rectTransform.anchoredPosition = new Vector2(ax, ay);

            if (LoggedPortraitDiagSprites.Add(portrait))
            {
                float worldW = pw / ppu;
                float worldH = ph / ppu;
                float srcX = -ax / scale;
                float srcY = ay / scale;
                float srcW = 56f / scale;
                float srcH = 64f / scale;
                Debug.Log(
                    $"[{ModEntry.ModDisplayName}] [PortraitFraming] key={emp?.PortraitKey ?? ""}, name={portrait.name}, " +
                    $"rect={pw:0.#}x{ph:0.#}, ppu={ppu:0.##}, world={worldW:0.##}x{worldH:0.##}, scale={scale:0.###}, " +
                    $"anchor=({headAnchor.x:0.#},{headAnchor.y:0.#})[{resolved.Source}], " +
                    $"srcCrop=({srcX:0.#},{srcY:0.#},{srcW:0.#}x{srcH:0.#})"
                );
            }
        }

        /// <summary>
        /// 统一测算并缓存任意立绘（原版 NPC / 高分辨率美化包 / 三叶 / L2&L3 子 Mod）的头顶有效锚点 (headCenterX, headTopY)，
        /// 坐标系为 sprite.rect 左上角起算像素；回退链：可选外部校准表 → 可读纹理 alpha 扫描 → tight 边界 → 33% 启发式。
        /// </summary>
        private static (Vector2 Anchor, string Source) ResolvePortraitHeadAnchor(Sprite sprite, string portraitKey, float ppu)
        {
            if (sprite == null) return (new Vector2(28f, 6f), "null");
            if (PortraitHeadAnchorCache.TryGetValue(sprite, out var cached)) return cached;

            float pw = sprite.rect.width;
            float ph = sprite.rect.height;
            float ppuScale = ppu > 0f ? (ppu / 100f) : 1f;
            float headCenterX = pw * 0.5f;
            float headTopY = ph * 0.25f;
            string source = "heuristic";

            if (WildePortraitAnchorConfig.TryGetAnchor(portraitKey, sprite.name, out var customAnchor))
            {
                headCenterX = Mathf.Clamp01(customAnchor.HeadX) * pw;
                headTopY = Mathf.Clamp01(customAnchor.HeadY) * ph;
                var customResult = (new Vector2(headCenterX, headTopY), "override");
                PortraitHeadAnchorCache[sprite] = customResult;
                return customResult;
            }

            bool measuredByPixels = false;
            try
            {
                if (sprite.texture != null && sprite.texture.isReadable)
                {
                    Rect tr = sprite.textureRect;
                    int rx = Mathf.Clamp(Mathf.FloorToInt(tr.x), 0, sprite.texture.width - 1);
                    int ry = Mathf.Clamp(Mathf.FloorToInt(tr.y), 0, sprite.texture.height - 1);
                    int rw = Mathf.Clamp(Mathf.FloorToInt(tr.width), 1, sprite.texture.width - rx);
                    int rh = Mathf.Clamp(Mathf.FloorToInt(tr.height), 1, sprite.texture.height - ry);
                    Color32[] pixels = sprite.texture.GetPixels32();
                    int texW = sprite.texture.width;

                    int step = (rw >= 512 || rh >= 512) ? 2 : 1;
                    int minTopSearchY = (rw >= 512 || rh >= 512) ? Mathf.FloorToInt(rh * 0.55f) : 0;

                    // 先扫上部 45% 区域（大幅降低超清大图首开扫描开销）；未命中再兜底扫描余下区域
                    int topRowInTr = -1;
                    for (int y = rh - 1; y >= minTopSearchY; y -= step)
                    {
                        int rowOffset = (ry + y) * texW + rx;
                        for (int x = 0; x < rw; x += step)
                        {
                            if (pixels[rowOffset + x].a > 32)
                            {
                                topRowInTr = y;
                                break;
                            }
                        }
                        if (topRowInTr >= 0) break;
                    }
                    if (topRowInTr < 0 && minTopSearchY > 0)
                    {
                        for (int y = minTopSearchY - 1; y >= 0; y -= step)
                        {
                            int rowOffset = (ry + y) * texW + rx;
                            for (int x = 0; x < rw; x += step)
                            {
                                if (pixels[rowOffset + x].a > 32)
                                {
                                    topRowInTr = y;
                                    break;
                                }
                            }
                            if (topRowInTr >= 0) break;
                        }
                    }

                    if (topRowInTr >= 0)
                    {
                        float offsetFromRectTop = ph - (sprite.textureRectOffset.y + (topRowInTr + 1));
                        float minBottomMargin = Mathf.Min(ph * 0.5f, 32f * ppuScale);
                        headTopY = Mathf.Clamp(offsetFromRectTop, 0f, Mathf.Max(0f, ph - minBottomMargin));

                        // 取头顶向下按 PPU 归一化的头部范围（44 × ppu/100 px）内的非透明像素水平质心，确保高清与偏心立绘均能精确居中
                        int headBandPx = Mathf.Clamp(Mathf.RoundToInt(44f * ppuScale), 24, rh);
                        int scanMinY = Mathf.Max(0, topRowInTr - headBandPx);
                        double sumX = 0;
                        long countX = 0;
                        for (int y = topRowInTr; y >= scanMinY; y -= step)
                        {
                            int rowOffset = (ry + y) * texW + rx;
                            for (int x = 0; x < rw; x += step)
                            {
                                if (pixels[rowOffset + x].a > 32)
                                {
                                    sumX += (sprite.textureRectOffset.x + x);
                                    countX++;
                                }
                            }
                        }
                        if (countX > 0) headCenterX = (float)(sumX / countX);
                        measuredByPixels = true;
                        source = "alpha";
                    }
                }
            }
            catch { }

            if (!measuredByPixels)
            {
                // 不可读原版图集纹理：优先使用 Unity Tight Sprite 紧包围盒偏移；若未做 Tight 裁切则按原版 NPC 头部标准比例锚点定位
                float topFromTight = ph - (sprite.textureRectOffset.y + sprite.textureRect.height);
                float minTightOffset = 2f * ppuScale;
                float maxTightOffset = ph - Mathf.Min(ph * 0.5f, 32f * ppuScale);
                if (topFromTight > minTightOffset && topFromTight < maxTightOffset)
                {
                    headTopY = topFromTight;
                    headCenterX = sprite.textureRectOffset.x + sprite.textureRect.width * 0.5f;
                    source = "tight";
                }
                else
                {
                    // 原版 NPC 全身/半身立绘未 Tight 裁切时，头顶基准位于整图高度约 33% 处
                    float maxHeuristicTop = Mathf.Max(0f, ph - Mathf.Min(ph * 0.5f, 48f * ppuScale));
                    headTopY = Mathf.Clamp(ph * 0.33f, 0f, maxHeuristicTop);
                    headCenterX = (sprite.pivot.x > 4f * ppuScale && sprite.pivot.x < pw - 4f * ppuScale) ? sprite.pivot.x : pw * 0.5f;
                    source = "heuristic";
                }
            }

            var anchor = (new Vector2(headCenterX, headTopY), source);
            PortraitHeadAnchorCache[sprite] = anchor;
            return anchor;
        }

        private void RefreshLed(EmployeeContainerData emp, WildeBalanceConfig bal)
        {
            if (emp == null)
            {
                _ledNode.image.color = ColLedNormal;
                _ledTip.TooltipText = WildeText.Get("wilde_dossier_led_normal");
                return;
            }

            switch (emp.VisualTier)
            {
                case EmployeeVisualTier.Green_Comfort:
                    _ledNode.image.color = ColLedComfort;
                    _ledTip.TooltipText = WildeText.Get(
                        "wilde_dossier_led_comfort",
                        Mathf.RoundToInt(bal.PricingAndEconomy.ComfortPriceBonus * 100f)
                    );
                    break;
                case EmployeeVisualTier.Red_Discomfort:
                    _ledNode.image.color = ColLedDiscomfort;
                    string baseDiscomfort = WildeText.Get("wilde_dossier_led_discomfort");
                    string causes = WildeEmployeeContainerService.BuildDiscomfortCauseSummary(emp);
                    _ledTip.TooltipText = !string.IsNullOrEmpty(causes)
                        ? $"{baseDiscomfort}\n{WildeText.Get("wilde_dossier_led_causes_line", causes)}"
                        : baseDiscomfort;
                    break;
                case EmployeeVisualTier.Grey_Dead:
                    _ledNode.image.color = ColLedDead;
                    _ledTip.TooltipText = WildeText.Get("wilde_dossier_led_dead");
                    break;
                default:
                    _ledNode.image.color = ColLedNormal;
                    _ledTip.TooltipText = WildeText.Get("wilde_dossier_led_normal");
                    break;
            }
        }

        private void RefreshHeaderBadges(EmployeeContainerData emp, UnitTypeDefinition unitType)
        {
            ClearObjects(_dynamicHeaderBadges);

            // v0.9.21：种族徽标始终保留，与子 Mod HeaderBadge（最多 2 枚，如性别/卖身客）在右上角并排展示（总计最多 3 枚，绝不替代）
            var badges = new List<DossierHeaderBadgeEntry>(3);

            Sprite raceBadge = LoadUiSprite("wilde_dossier_badge_human");
            if (raceBadge != null)
            {
                string raceName = WildeClientOperationsService.GetRaceDisplayName(emp?.UnitTypeId ?? "human");
                badges.Add(new DossierHeaderBadgeEntry
                {
                    Sprite = raceBadge,
                    Tint = ColPaper,
                    Tooltip = raceName
                });
            }

            int subModAdded = 0;
            var sections = CollectMatchingSections(DossierSlotAnchor.HeaderBadge, emp, unitType);
            for (int i = 0; i < sections.Count && subModAdded < 2; i++)
            {
                try
                {
                    var items = sections[i].GetHeaderBadges?.Invoke(emp, unitType);
                    if (items == null) continue;
                    foreach (var b in items)
                    {
                        if (b?.Sprite == null) continue;
                        badges.Add(b);
                        subModAdded++;
                        if (subModAdded >= 2) break;
                    }
                }
                catch { }
            }

            int rightX = 28;
            for (int i = badges.Count - 1; i >= 0; i--)
            {
                rightX -= 8;
                var b = badges[i];
                var node = TreeNodeRender.Instantiate().SetParent(_headerBadgeRoot);
                node.image.sprite = b.Sprite;
                node.image.type = Image.Type.Simple;
                node.image.color = b.Tint;
                node.image.raycastTarget = false;
                node.image.enabled = true;
                MachineryStyle.Place(node, rightX, 0, 8, 8);
                _dynamicHeaderBadges.Add(node.gameObject);

                if (!string.IsNullOrEmpty(b.Tooltip))
                {
                    var tip = CreateTipHotspot(_headerBadgeRoot, rightX, 0, 8, 8);
                    tip.TooltipText = b.Tooltip;
                    _dynamicHeaderBadges.Add(tip.handler.gameObject);
                }
                rightX -= 2;
            }
        }

        private void RefreshVitalsSection(EmployeeContainerData emp, UnitTypeDefinition unitType, bool isDead, WildeBalanceConfig bal)
        {
            // T2-14 UiRouteMode + DECISIONS #4 VitalsOverride：
            // 若存在命中的 VitalsOverride 区块（如 L3 纯电改造体能源条），整块替换默认人类维生框
            ClearChildren(_overrideVitalsRoot);
            var overrideSections = CollectMatchingSections(DossierSlotAnchor.VitalsOverride, emp, unitType);
            bool usedOverride = false;

            if (overrideSections.Count > 0 &&
                (unitType == null || unitType.UiRouteMode != UnitUiRouteMode.GenericEmployeePanel || overrideSections[0].AppliesTo != null))
            {
                var reg = overrideSections[0];
                if (reg.BuildVitalsOverride != null)
                {
                    try
                    {
                        var ctx = CreatePageContext(_overrideVitalsRoot, ContentWidth, VitalsHeight, emp, unitType);
                        reg.BuildVitalsOverride(ctx);
                        usedOverride = _overrideVitalsRoot.rectTransform.childCount > 0;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[{ModEntry.ModDisplayName}] VitalsOverride 渲染异常，回退 L1 维生框: {ex.Message}");
                        ClearChildren(_overrideVitalsRoot);
                        usedOverride = false;
                    }
                }
            }

            _overrideVitalsRoot.gameObject.SetActive(usedOverride);
            _defaultVitalsRoot.gameObject.SetActive(!usedOverride);
            if (usedOverride) return;

            if (emp == null)
            {
                ApplyBar(_barSat, _valSatText, _tipSat, 0f, "—", ColDisabled, string.Empty);
                ApplyBar(_barFood, _valFoodText, _tipFood, 0f, "—", ColDisabled, string.Empty);
                ApplyBar(_barWater, _valWaterText, _tipWater, 0f, "—", ColDisabled, string.Empty);
                _fatigueText.text.text = "—";
                _sentinelIcon.gameObject.SetActive(false);
                _sentinelText.gameObject.SetActive(false);
                return;
            }

            if (isDead)
            {
                ApplyBar(_barSat, _valSatText, _tipSat, 0f, "—", ColDisabled, WildeText.Get("wilde_dossier_led_dead"));
                ApplyBar(_barFood, _valFoodText, _tipFood, 0f, "—", ColDisabled, WildeText.Get("wilde_dossier_led_dead"));
                ApplyBar(_barWater, _valWaterText, _tipWater, 0f, "—", ColDisabled, WildeText.Get("wilde_dossier_led_dead"));
                _fatigueText.text.text = WildeText.Get("wilde_dossier_fatigue_dead");
                _fatigueText.text.color = ColInkSub;
            }
            else
            {
                float satRatio = Mathf.Clamp01(emp.Satisfaction / 100f);
                float foodRatio = Mathf.Clamp01(emp.HungerValue / 100f);
                float waterRatio = Mathf.Clamp01(emp.HydrationValue / 100f);

                ApplyBar(_barSat, _valSatText, _tipSat, satRatio, emp.Satisfaction.ToString(), PickStatusColor(emp.Satisfaction),
                    $"{WildeText.Get("wilde_dossier_bar_sat")}: {emp.Satisfaction}/100");
                ApplyBar(_barFood, _valFoodText, _tipFood, foodRatio, $"{emp.HungerValue}%", PickStatusColor(emp.HungerValue),
                    $"{WildeText.Get("wilde_dossier_bar_food")}: {emp.HungerValue}%");
                ApplyBar(_barWater, _valWaterText, _tipWater, waterRatio, $"{emp.HydrationValue}%", PickStatusColor(emp.HydrationValue),
                    $"{WildeText.Get("wilde_dossier_bar_water")}: {emp.HydrationValue}%");

                int maxDoses = bal.ConsumablesAndDrugs.AntiFatigueMaxDosesPerCycle;
                if (emp.FatigueDaysRemaining > 0)
                {
                    _fatigueText.text.text = WildeText.Get("wilde_dossier_fatigue_days", emp.FatigueDaysRemaining, emp.AntiFatigueDosesThisCycle, maxDoses);
                    _fatigueText.text.color = ColStampOrange;
                }
                else
                {
                    _fatigueText.text.text = WildeText.Get("wilde_dossier_fatigue_ready");
                    _fatigueText.text.color = ColInk;
                }
            }

            // 哨兵综合征行：仅患病角色显示，其他角色留空（DOSSIER_UI_AESTHETIC_REVIEW.md §2.2）
            bool showSentinel = emp.HasSentinelSyndrome;
            _sentinelIcon.gameObject.SetActive(showSentinel);
            _sentinelText.gameObject.SetActive(showSentinel);
            if (showSentinel)
            {
                if (isDead)
                {
                    _sentinelIcon.image.color = ColDisabled;
                    _sentinelText.text.color = ColDisabled;
                    _sentinelText.text.text = WildeText.Get("wilde_dossier_sentinel_dead");
                }
                else if (emp.SentinelSafeDaysRemaining <= 0)
                {
                    _sentinelIcon.image.color = ColStampRed;
                    _sentinelText.text.color = ColStampRed;
                    _sentinelText.text.text = WildeText.Get("wilde_dossier_sentinel_overdue", emp.SentinelIrreversibleDamage.ToString("0"));
                }
                else
                {
                    _sentinelIcon.image.color = ColStampCyan;
                    _sentinelText.text.color = ColStampCyan;
                    _sentinelText.text.text = WildeText.Get("wilde_dossier_sentinel_safe", emp.SentinelSafeDaysRemaining);
                }
            }
        }

        private void RefreshStampWall(EmployeeContainerData emp, UnitTypeDefinition unitType, bool isDead)
        {
            ClearObjects(_dynamicStamps);
            if (emp == null) return;

            var stamps = new List<DossierStampEntry>();

            // 优先级 0：红色健康告警（逐枚挂上成因 Tooltip，数据外置 status_cause_tips）
            if (emp.HasDrugOverdoseInjury)
            {
                string lbl = WildeText.Get("wilde_dossier_stamp_overdose");
                stamps.Add(new DossierStampEntry
                {
                    Text = lbl,
                    Color = ColStampRed,
                    SortPriority = 0,
                    Tooltip = BuildStatusCauseTooltip(lbl, WildeBalanceConfig.GetStatusCauseTipKey("overdose", "wilde_tip_cause_overdose"))
                });
            }
            if (emp.HasInsomniaDebuff)
            {
                string lbl = WildeText.Get("wilde_dossier_stamp_insomnia");
                stamps.Add(new DossierStampEntry
                {
                    Text = lbl,
                    Color = ColStampRed,
                    SortPriority = 0,
                    Tooltip = BuildStatusCauseTooltip(lbl, WildeBalanceConfig.GetStatusCauseTipKey("insomnia", "wilde_tip_cause_insomnia"))
                });
            }
            if (emp.HasSentinelSyndrome && emp.SentinelSafeDaysRemaining <= 0 && !isDead)
            {
                string lbl = WildeText.Get("wilde_dossier_stamp_sentinel");
                string detail = WildeText.Get("wilde_tip_emp_sentinel", emp.SentinelSafeDaysRemaining, emp.SentinelIrreversibleDamage.ToString("0.#"));
                string cause = BuildStatusCauseTooltip(lbl, WildeBalanceConfig.GetStatusCauseTipKey("sentinel", "wilde_tip_cause_sentinel"));
                stamps.Add(new DossierStampEntry
                {
                    Text = lbl,
                    Color = ColStampRed,
                    SortPriority = 0,
                    Tooltip = $"{cause}\n{detail}"
                });
            }
            if (emp.HealthConditions != null)
            {
                if (emp.HealthConditions.Contains(HealthConditionType.Injured))
                {
                    string lbl = WildeText.Get("wilde_dossier_stamp_injured");
                    stamps.Add(new DossierStampEntry
                    {
                        Text = lbl,
                        Color = ColStampRed,
                        SortPriority = 0,
                        Tooltip = BuildStatusCauseTooltip(lbl, WildeBalanceConfig.GetStatusCauseTipKey("injured", "wilde_tip_cause_injured"))
                    });
                }
                if (emp.HealthConditions.Contains(HealthConditionType.Disease))
                {
                    string lbl = WildeText.Get("wilde_dossier_stamp_sick");
                    stamps.Add(new DossierStampEntry
                    {
                        Text = lbl,
                        Color = ColStampRed,
                        SortPriority = 0,
                        Tooltip = BuildStatusCauseTooltip(lbl, WildeBalanceConfig.GetStatusCauseTipKey("disease", "wilde_tip_cause_disease"))
                    });
                }
                if (emp.HealthConditions.Contains(HealthConditionType.BodyDiscomfort))
                {
                    string lbl = WildeText.Get("wilde_dossier_body_discomfort");
                    stamps.Add(new DossierStampEntry
                    {
                        Text = lbl,
                        Color = ColStampRed,
                        SortPriority = 0,
                        Tooltip = BuildBodyDiscomfortTooltip(emp, lbl)
                    });
                }
            }

            // 优先级 1（橙瑕疵）& 优先级 2（青中性特质）
            if (emp.Tags != null)
            {
                for (int i = 0; i < emp.Tags.Count; i++)
                {
                    string tagId = emp.Tags[i];
                    if (string.IsNullOrEmpty(tagId)) continue;
                    // 过夜状态由子 Mod StampWall 注入带剩余天数与清理提示的专属印章，此处跳过避免重复渲染无时间印章
                    if (tagId.StartsWith("pimp_after_", StringComparison.OrdinalIgnoreCase)) continue;
                    bool isFlaw = false;
                    if (ModEntry.DispatchRegistry != null && ModEntry.DispatchRegistry.TryGetTagDefinition(tagId, out var td) && td != null)
                    {
                        if (string.Equals(td.Category, "aftercare", StringComparison.OrdinalIgnoreCase)) continue;
                        isFlaw = !td.CanBeLiked && td.CanBeDisliked;
                    }
                    string tagName = WildeClientOperationsService.GetTagDisplayName(tagId);
                    stamps.Add(new DossierStampEntry
                    {
                        Text = tagName,
                        Color = isFlaw ? ColStampOrange : ColStampCyan,
                        SortPriority = isFlaw ? 1 : 2,
                        Tooltip = WildeTagPoolConfig.BuildTagTooltip(tagId)
                    });
                }
            }

            // 优先级 3：灰归档（已故 / 到期）
            if (isDead)
                stamps.Add(new DossierStampEntry { Text = WildeText.Get("wilde_dossier_stamp_dead"), Color = ColStampGray, SortPriority = 3 });
            else if (emp.ContractDaysRemaining == 0)
                stamps.Add(new DossierStampEntry { Text = WildeText.Get("wilde_dossier_stamp_expired"), Color = ColStampGray, SortPriority = 3 });

            // 子 Mod StampWall 区块槽注入
            var extStampSections = CollectMatchingSections(DossierSlotAnchor.StampWall, emp, unitType);
            for (int i = 0; i < extStampSections.Count; i++)
            {
                try
                {
                    var extra = extStampSections[i].GetStamps?.Invoke(emp, unitType);
                    if (extra == null) continue;
                    foreach (var s in extra)
                    {
                        if (s != null && !string.IsNullOrEmpty(s.Text)) stamps.Add(s);
                    }
                }
                catch { }
            }

            // 按红→橙→青→灰稳定排序（保留 WildeTagSortService 的同级原序）
            var indexedStamps = new List<(DossierStampEntry entry, int index)>(stamps.Count);
            for (int i = 0; i < stamps.Count; i++) indexedStamps.Add((stamps[i], i));
            indexedStamps.Sort((a, b) =>
            {
                int cmp = a.entry.SortPriority.CompareTo(b.entry.SortPriority);
                return cmp != 0 ? cmp : a.index.CompareTo(b.index);
            });
            for (int i = 0; i < indexedStamps.Count; i++) stamps[i] = indexedStamps[i].entry;

            LayoutStampWallPaginated(_stampContainer, stamps, ContentWidth - 6, maxRows: 2, seedKey: emp.EmployeeId ?? string.Empty, _dynamicStamps);
        }

        private void RefreshContractSeal(EmployeeContainerData emp, bool isDead)
        {
            string text;
            Color col;
            if (isDead)
            {
                text = WildeText.Get("wilde_dossier_seal_dead");
                col = ColStampRed;
            }
            else if (emp == null || (WildeSaveRepository.Current != null && !WildeSaveRepository.Current.Employees.ContainsKey(emp.EmployeeId)))
            {
                text = WildeText.Get("wilde_dossier_seal_pending");
                col = ColInkSub;
            }
            else if (emp.ContractDaysRemaining == 0)
            {
                text = WildeText.Get("wilde_dossier_seal_expired");
                col = ColStampGray;
            }
            else if (emp.IsDeployed)
            {
                text = WildeText.Get("wilde_dossier_seal_deployed");
                col = ColStampCyan;
            }
            else
            {
                text = WildeText.Get("wilde_dossier_seal_active");
                col = ColInk;
            }

            _sealNode.image.color = col;
            _sealText.text.color = col;
            _sealText.text.text = text;
        }

        private void RefreshBottomAction(EmployeeContainerData emp, UnitTypeDefinition unitType)
        {
            if (_activeBottomActionBtn != null)
            {
                try { UnityEngine.Object.Destroy(_activeBottomActionBtn.handler.gameObject); } catch { }
                _activeBottomActionBtn = null;
            }

            var sections = CollectMatchingSections(DossierSlotAnchor.BottomAction, emp, unitType);
            for (int i = 0; i < sections.Count; i++)
            {
                try
                {
                    var entry = sections[i].GetBottomAction?.Invoke(emp, _ownerItem, unitType);
                    if (entry == null || string.IsNullOrEmpty(entry.Label)) continue;

                    var btn = new MachineryButton(entry.Label, () =>
                    {
                        try { entry.OnClick?.Invoke(); } catch { }
                    }, 52, 16);
                    if (!string.IsNullOrEmpty(entry.Tooltip)) btn.SetDescription(entry.Tooltip);
                    btn.SetDisabled(!entry.Enabled);
                    btn.handler.SetParent(_bottomActionHost);
                    btn.Validate();
                    btn.handler.rectTransform.anchoredPosition = Vector2.zero;
                    _activeBottomActionBtn = btn;
                    break; // §7 视觉护栏：仅允许一个 52×16 按钮位
                }
                catch { }
            }
        }
    }
}
