using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using WildeHumanMod.Api;
using WildeHumanMod.Text;

namespace WildeHumanMod.Config
{
    /// <summary>
    /// 系列级核心议价 Tag 池配置（严格映射 config/wilde_tags.json，与 wilde_balance.json 同款零权限版本化契约）：
    /// - 支持玩家/二创作者无需重编 DLL 直接增删自定义 Tag、阵营权重、独立议价乘区与多句委托台词；
    /// - 内置 Tag 使用 "key:wilde_tag_*" 指向 Localization/zh.csv + en.csv，保证中英双语零重复文本源；
    /// - 外部自定义 Tag 可直接填纯文本字面量（零门槛开箱即用）或 "key:..." 键引用；
    /// - 全部注册入 ILaborDispatchApi.RegisterTag，成为 L1/L2/L3 统一议价与台词判定基座。
    /// </summary>
    public class WildeTagPoolConfig
    {
        public const string RelativeConfigPath = "config/wilde_tags.json";
        public const string CurrentSchemaVersion = "1.2.0";

        [JsonProperty("version")]
        public string Version { get; set; } = CurrentSchemaVersion;

        [JsonProperty("tag_aliases")]
        public Dictionary<string, string> TagAliases { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("tags")]
        public List<TagConfigEntry> Tags { get; set; } = new List<TagConfigEntry>();

        public static WildeTagPoolConfig Current { get; private set; } = CreateDefault();
        public static string LoadedSource { get; private set; } = "DefaultFallback";
        private static readonly Dictionary<string, string> RuntimeAliases =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static string MigrateTagPool(string json)
        {
            var root = JsonConvert.DeserializeObject<JObject>(json, new JsonSerializerSettings
            {
                FloatParseHandling = FloatParseHandling.Decimal, DateParseHandling = DateParseHandling.None
            });
            string version = (string)root?["version"];
            if (version == CurrentSchemaVersion) return json;
            if (version != "1.0.0" && version != "1.1.0") return null;
            var defaults = CreateDefault();
            var tags = root["tags"] as JArray ?? new JArray();
            var aliases = root["tag_aliases"] as JObject ?? new JObject();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in tags)
                if (row is JObject entry) ids.Add((string)entry["tag_id"]);
            foreach (var entry in defaults.Tags)
                if (ids.Add(entry.TagId)) tags.Add(JObject.FromObject(entry));
            foreach (var pair in defaults.TagAliases)
                if (aliases.GetValue(pair.Key, StringComparison.OrdinalIgnoreCase) == null)
                    aliases.Add(pair.Key, pair.Value);
            root["tags"] = tags;
            root["tag_aliases"] = aliases;
            root["version"] = CurrentSchemaVersion;
            return root.ToString(Formatting.Indented);
        }

        public static WildeTagPoolConfig LoadOrInitialize(string modId)
        {
            try
            {
                string rawJson = WildeConfigFiles.ReadVersioned<WildeTagPoolConfig>(
                    modId, RelativeConfigPath, CurrentSchemaVersion, config => config.Version, out var source, MigrateTagPool);
                if (source != null) LoadedSource = source;

                if (!string.IsNullOrWhiteSpace(rawJson))
                {
                    var parsed = JsonConvert.DeserializeObject<WildeTagPoolConfig>(rawJson);
                    if (parsed != null && parsed.Tags != null && parsed.Tags.Count > 0)
                    {
                        parsed.EnsureNonNull();
                        parsed.MergeMissingDefaultTraits();
                        Current = parsed;
                        if (WildeModSettings.DebugLogEnabled)
                        {
                            Debug.Log($"[{ModEntry.ModDisplayName}] 自定义 Tag 池配置加载成功 (version={Current.Version}, source={LoadedSource}, tags={Current.Tags.Count}, aliases={Current.TagAliases.Count})。");
                        }
                        return Current;
                    }
                }

                Current = CreateDefault();
                LoadedSource = "GeneratedDefault";
                WildeConfigFiles.WriteDefault(modId, RelativeConfigPath, Current);
                Debug.LogWarning($"[{ModEntry.ModDisplayName}] 未找到外部 {RelativeConfigPath}，已自动生成默认 v{Current.Version} Tag 池配置。");
            }
            catch (Exception ex)
            {
                Current = CreateDefault();
                LoadedSource = "ErrorFallback";
                Debug.LogError($"[{ModEntry.ModDisplayName}] 读取 {RelativeConfigPath} 失败，已回退内置默认 Tag 池: {ex.Message}");
            }

            return Current;
        }

        /// <summary>
        /// 将当前配置表中的所有 Tag 注册进 ILaborDispatchApi（不覆盖子 Mod 已注册的外部 Tag）
        /// </summary>
        public static void RegisterConfiguredTags(LaborDispatchRegistry registry)
        {
            if (registry == null || Current?.Tags == null) return;
            foreach (var entry in Current.Tags)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.TagId)) continue;
                registry.RegisterTag(ModEntry.ModId, entry.ToDefinition(ModEntry.ModId));
            }
        }

        public static void RegisterRuntimeAlias(string aliasTagId, string canonicalTagId)
        {
            if (string.IsNullOrWhiteSpace(aliasTagId) || string.IsNullOrWhiteSpace(canonicalTagId)) return;
            RuntimeAliases[aliasTagId.Trim()] = canonicalTagId.Trim();
        }

        public static void UnregisterRuntimeAlias(string aliasTagId)
        {
            if (string.IsNullOrWhiteSpace(aliasTagId)) return;
            RuntimeAliases.Remove(aliasTagId.Trim());
        }

        public static string ResolveAlias(string tagId)
        {
            if (string.IsNullOrWhiteSpace(tagId)) return string.Empty;
            string trimmed = tagId.Trim();
            if (RuntimeAliases.TryGetValue(trimmed, out var runtimeMapped) && !string.IsNullOrWhiteSpace(runtimeMapped))
            {
                return runtimeMapped.Trim();
            }
            if (Current?.TagAliases != null && Current.TagAliases.TryGetValue(trimmed, out var mapped) && !string.IsNullOrWhiteSpace(mapped))
            {
                return mapped.Trim();
            }
            return trimmed;
        }

        // 内置名字兜底：配置/本地化缺名时不要让简报、档案直接显示 tech_handy 这类原始 id
        private static readonly Dictionary<string, string> BuiltinTagNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "strong", "体格健壮" }, { "enduring", "吃苦耐劳" }, { "presentable", "仪态得体" },
            { "polite", "礼貌周到" }, { "efficient", "高效干练" }, { "tidy", "细致整洁" },
            { "tech_handy", "懂点机械" }, { "discreet", "口风严实" }, { "gentle", "温和耐心" },
            { "punctual", "守时守信" }, { "talkative", "话多嘴碎" }, { "clumsy", "毛手毛脚" },
            { "sluggish", "拖沓磨蹭" }, { "unpunctual", "不守时间" }, { "loudmouth", "大嘴巴" },
            { "impatient", "性子急躁" }, { "technophobe", "机器盲" }, { "picky", "挑三拣四" }
        };

        private static readonly Dictionary<string, string> BuiltinDimensionNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "appearance", "外貌" }, { "physique", "体格" }, { "eloquence", "口才" },
            { "dexterity", "灵巧" }, { "presentability", "仪态" }
        };

        private static readonly Dictionary<string, string> BuiltinTierNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "appearance/plain", "普通" }, { "appearance/medium", "中等" }, { "appearance/good", "不错" }, { "appearance/fine", "出众" },
            { "physique/weak", "孱弱" }, { "physique/medium", "中等" }, { "physique/strong", "强壮" }, { "physique/brawny", "魁梧" },
            { "eloquence/clumsy", "笨嘴" }, { "eloquence/medium", "中等" }, { "eloquence/eloquent", "健谈" }, { "eloquence/silver", "巧舌" },
            { "dexterity/clumsy", "笨拙" }, { "dexterity/medium", "中等" }, { "dexterity/deft", "灵巧" }, { "dexterity/master", "精通" },
            { "presentability/rough", "粗陋" }, { "presentability/medium", "中等" }, { "presentability/graceful", "优雅" }, { "presentability/refined", "高雅" }
        };

        /// <summary>维度档位标签（wilde_dim_&lt;维度&gt;_&lt;档位&gt;）与内置气质标签的中文名兜底。</summary>
        internal static string ResolveBuiltinTagName(string tagId)
        {
            if (string.IsNullOrWhiteSpace(tagId)) return string.Empty;
            if (BuiltinTagNames.TryGetValue(tagId, out var name)) return name;
            const string dimPrefix = "wilde_dim_";
            if (!tagId.StartsWith(dimPrefix, StringComparison.OrdinalIgnoreCase)) return string.Empty;

            string rest = tagId.Substring(dimPrefix.Length);
            foreach (var pair in BuiltinDimensionNames)
            {
                string tierPrefix = pair.Key + "_";
                if (!rest.StartsWith(tierPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                string tier = rest.Substring(tierPrefix.Length);
                string dimKey = dimPrefix + pair.Key;
                string dimName = WildeText.HasKey(dimKey) ? WildeText.Get(dimKey) : pair.Value;
                string tierKey = "wilde_tier_dim_" + pair.Key + "_" + tier;
                string tierName = WildeText.HasKey(tierKey) ? WildeText.Get(tierKey) : null;
                if (string.IsNullOrWhiteSpace(tierName)) BuiltinTierNames.TryGetValue(pair.Key + "/" + tier, out tierName);
                return string.IsNullOrWhiteSpace(tierName) ? dimName : dimName + "·" + tierName;
            }
            return string.Empty;
        }

        public static string ResolveDisplayName(DispatchTagDefinition def)
        {
            if (def == null) return string.Empty;
            if (!string.IsNullOrWhiteSpace(def.DisplayNameKey))
            {
                string raw = def.DisplayNameKey.StartsWith(WildeText.KeyPrefix, StringComparison.OrdinalIgnoreCase)
                    ? def.DisplayNameKey
                    : WildeText.KeyPrefix + def.DisplayNameKey;
                string localized = WildeText.ResolveEntry(def.OwnerModId, raw, def.DisplayName);
                if (!string.IsNullOrWhiteSpace(localized))
                {
                    return localized;
                }
            }
            if (string.IsNullOrWhiteSpace(def.DisplayName) ||
                string.Equals(def.DisplayName, def.TagId, StringComparison.OrdinalIgnoreCase))
            {
                string builtin = ResolveBuiltinTagName(def.TagId);
                if (!string.IsNullOrWhiteSpace(builtin)) return builtin;
            }
            return !string.IsNullOrWhiteSpace(def.DisplayName) ? def.DisplayName : def.TagId;
        }

        public static string ResolveDescription(DispatchTagDefinition def)
        {
            if (def == null || string.IsNullOrWhiteSpace(def.DescriptionKey)) return string.Empty;
            string key = def.DescriptionKey.StartsWith(WildeText.KeyPrefix, StringComparison.OrdinalIgnoreCase)
                ? def.DescriptionKey.Substring(WildeText.KeyPrefix.Length)
                : def.DescriptionKey;
            if (string.IsNullOrWhiteSpace(key)) return string.Empty;

            if (!WildeText.HasKey(key, def.OwnerModId))
            {
                return string.Empty;
            }
            string resolved = WildeText.ResolveEntry(def.OwnerModId, WildeText.KeyPrefix + key, string.Empty);
            if (string.IsNullOrWhiteSpace(resolved) || string.Equals(resolved, key, StringComparison.Ordinal))
            {
                return string.Empty;
            }
            return resolved;
        }

        public static string BuildTagTooltip(string tagId)
        {
            if (string.IsNullOrWhiteSpace(tagId)) return string.Empty;
            string title = WildeHumanMod.Operations.WildeClientOperationsService.GetTagDisplayName(tagId);
            if (ModEntry.DispatchRegistry == null ||
                !ModEntry.DispatchRegistry.TryGetTagDefinition(tagId, out var def) ||
                def == null)
            {
                return title;
            }

            var lines = new List<string>(3) { title };
            string desc = ResolveDescription(def);
            if (!string.IsNullOrWhiteSpace(desc))
            {
                lines.Add(desc);
            }

            float likeBonus = def.CanBeLiked
                ? WildeHumanMod.Operations.WildePricingAndDeploymentService.GetEffectiveTagLikedBonus(def.TagId)
                : 0f;
            float dislikePen = def.CanBeDisliked
                ? WildeHumanMod.Operations.WildePricingAndDeploymentService.GetEffectiveTagDislikedPenalty(def.TagId)
                : 0f;

            string likeText = likeBonus >= 0f ? $"+{likeBonus:P0}" : $"{likeBonus:P0}";
            string dislikeText = dislikePen > 0f ? $"+{dislikePen:P0}" : $"{dislikePen:P0}";

            if (def.CanBeLiked && def.CanBeDisliked)
            {
                lines.Add(WildeText.Get("wilde_tip_tag_econ_both", likeText, dislikeText));
            }
            else if (def.CanBeLiked)
            {
                lines.Add(WildeText.Get("wilde_tip_tag_econ_like", likeText));
            }
            else if (def.CanBeDisliked)
            {
                lines.Add(WildeText.Get("wilde_tip_tag_econ_dislike", dislikeText));
            }

            if (WildeDimensionConfig.TryGetDimensionTierIndex(def.TagId, out _, out _) &&
                WildeText.HasKey("wilde_tip_dim_gte_rule"))
            {
                lines.Add(WildeText.Get("wilde_tip_dim_gte_rule"));
            }

            return string.Join("\n", lines);
        }

        private void EnsureNonNull()
        {
            TagAliases = TagAliases != null
                ? new Dictionary<string, string>(TagAliases, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Tags ??= new List<TagConfigEntry>();
            for (int i = 0; i < Tags.Count; i++)
            {
                Tags[i]?.EnsureNonNull();
            }
        }

        public static WildeTagPoolConfig CreateDefault()
        {
            var cfg = new WildeTagPoolConfig
            {
                Version = CurrentSchemaVersion,
                TagAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    { "hardworking", "enduring" }
                },
                Tags = new List<TagConfigEntry>
                {
                    BuildL1Tag("strong", "体格健壮", "physical", 1.1f, 1.0f, true, true, 0.20f, -0.25f, null,
                        llLike: 2.2f, bmLike: 1.3f, ulLike: 0.35f, revLike: 1.8f,
                        llDislike: 0.4f, bmDislike: 0.7f, ulDislike: 1.5f, revDislike: 0.5f),
                    BuildL1Tag("enduring", "吃苦耐劳", "physical", 1.1f, 1.1f, true, true, 0.20f, -0.25f, null,
                        llLike: 2.0f, bmLike: 1.3f, ulLike: 0.5f, revLike: 2.0f,
                        llDislike: 0.5f, bmDislike: 0.8f, ulDislike: 1.2f, revDislike: 0.4f),
                    BuildL1Tag("presentable", "仪态得体", "service", 1.1f, 1.0f, true, true, 0.25f, -0.25f, null,
                        llLike: 0.5f, bmLike: 1.0f, ulLike: 2.4f, revLike: 0.8f,
                        llDislike: 1.4f, bmDislike: 0.9f, ulDislike: 0.4f, revDislike: 1.5f),
                    BuildL1Tag("polite", "礼貌周到", "service", 1.0f, 1.0f, true, true, 0.20f, -0.25f, null,
                        llLike: 0.7f, bmLike: 0.6f, ulLike: 2.2f, revLike: 0.9f,
                        llDislike: 1.1f, bmDislike: 1.4f, ulDislike: 0.4f, revDislike: 1.3f),
                    BuildL1Tag("efficient", "高效干练", "professional", 1.1f, 1.0f, true, true, 0.20f, -0.25f, new[] { "sluggish" },
                        llLike: 1.4f, bmLike: 1.4f, ulLike: 1.4f, revLike: 1.6f,
                        llDislike: 0.7f, bmDislike: 0.7f, ulDislike: 0.7f, revDislike: 0.6f),
                    BuildL1Tag("tidy", "细致整洁", "professional", 1.0f, 1.0f, true, true, 0.20f, -0.25f, new[] { "clumsy" },
                        llLike: 0.8f, bmLike: 0.8f, ulLike: 2.0f, revLike: 1.0f,
                        llDislike: 1.2f, bmDislike: 1.0f, ulDislike: 0.5f, revDislike: 1.0f),
                    BuildL1Tag("tech_handy", "懂点机械", "professional", 1.0f, 0.9f, true, true, 0.22f, -0.25f, new[] { "technophobe" },
                        llLike: 1.8f, bmLike: 1.5f, ulLike: 0.6f, revLike: 1.9f,
                        llDislike: 0.6f, bmDislike: 0.7f, ulDislike: 1.2f, revDislike: 0.5f),
                    BuildL1Tag("discreet", "口风严实", "temperament", 1.1f, 0.9f, true, true, 0.25f, -0.25f, new[] { "talkative", "loudmouth" },
                        llLike: 0.7f, bmLike: 2.4f, ulLike: 1.5f, revLike: 2.2f,
                        llDislike: 0.9f, bmDislike: 0.3f, ulDislike: 0.7f, revDislike: 0.4f),
                    BuildL1Tag("gentle", "温和耐心", "temperament", 1.0f, 1.0f, true, true, 0.20f, -0.25f, new[] { "impatient" },
                        llLike: 1.0f, bmLike: 0.5f, ulLike: 1.6f, revLike: 1.2f,
                        llDislike: 1.0f, bmDislike: 1.5f, ulDislike: 0.6f, revDislike: 0.9f),
                    BuildL1Tag("punctual", "守时守信", "temperament", 1.0f, 1.0f, true, true, 0.20f, -0.25f, new[] { "unpunctual" },
                        llLike: 1.2f, bmLike: 1.4f, ulLike: 1.4f, revLike: 1.6f,
                        llDislike: 0.8f, bmDislike: 0.6f, ulDislike: 0.7f, revDislike: 0.5f),
                    // 3 个旧版瑕疵（兼容旧档迁移保留）
                    BuildL1FlawTag("talkative", "话多嘴碎", 1.2f, 0.55f, -0.30f, new[] { "discreet" },
                        llDislike: 1.1f, bmDislike: 2.5f, ulDislike: 1.9f, revDislike: 2.3f),
                    BuildL1FlawTag("clumsy", "毛手毛脚", 1.2f, 0.55f, -0.30f, new[] { "tidy" },
                        llDislike: 1.4f, bmDislike: 1.3f, ulDislike: 2.4f, revDislike: 1.5f),
                    BuildL1FlawTag("sluggish", "拖沓磨蹭", 1.2f, 0.55f, -0.25f, new[] { "efficient" },
                        llDislike: 2.1f, bmDislike: 1.7f, ulDislike: 1.5f, revDislike: 1.9f),
                    // 5 个活跃 L1 瑕疵特征（供求职者瑕疵与雇主特征厌恶池使用，绝不与五维混抽）
                    BuildL1FlawTag("unpunctual", "不守时间", 1.2f, 0.45f, -0.25f, new[] { "punctual" },
                        llDislike: 1.8f, bmDislike: 1.6f, ulDislike: 1.7f, revDislike: 2.0f),
                    BuildL1FlawTag("loudmouth", "大嘴巴", 1.2f, 0.45f, -0.25f, new[] { "discreet" },
                        llDislike: 1.0f, bmDislike: 2.5f, ulDislike: 1.8f, revDislike: 2.3f),
                    BuildL1FlawTag("impatient", "性子急躁", 1.1f, 0.45f, -0.20f, new[] { "gentle" },
                        llDislike: 1.2f, bmDislike: 1.1f, ulDislike: 2.1f, revDislike: 1.3f),
                    BuildL1FlawTag("technophobe", "机器盲", 1.1f, 0.45f, -0.25f, new[] { "tech_handy" },
                        llDislike: 1.9f, bmDislike: 1.5f, ulDislike: 0.9f, revDislike: 1.8f),
                    BuildL1FlawTag("picky", "挑三拣四", 1.0f, 0.40f, -0.20f, null,
                        llDislike: 1.7f, bmDislike: 1.4f, ulDislike: 1.3f, revDislike: 1.6f)
                }
            };
            cfg.EnsureNonNull();
            return cfg;
        }

        private void MergeMissingDefaultTraits()
        {
            var defaults = CreateDefault();
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Tags.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(Tags[i]?.TagId)) existing.Add(Tags[i].TagId);
            }
            for (int i = 0; i < defaults.Tags.Count; i++)
            {
                var def = defaults.Tags[i];
                if (def != null && !string.IsNullOrWhiteSpace(def.TagId) && existing.Add(def.TagId))
                {
                    Tags.Add(def);
                }
            }
        }

        private static TagConfigEntry BuildL1Tag(
            string id, string cn, string category,
            float poolWeight, float candWeight,
            bool canLike, bool canDislike,
            float? likeBonus, float? dislikePenalty,
            string[] opposites,
            float llLike, float bmLike, float ulLike, float revLike,
            float llDislike, float bmDislike, float ulDislike, float revDislike)
        {
            var req = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
            {
                { "FACTION_LOWER_LEVEL", MakeKeyList($"wilde_tag_{id}_anchor", 3) },
                { "FACTION_BLACK_MARKET", MakeKeyList($"wilde_tag_{id}_anchor", 3) },
                { "FACTION_UPPER_LEVEL", MakeKeyList($"wilde_tag_{id}_anchor", 3) },
                { "FACTION_REVOLUTION", MakeKeyList($"wilde_tag_{id}_anchor", 3) },
                { "default", MakeKeyList($"wilde_tag_{id}_anchor", 3) }
            };

            return new TagConfigEntry
            {
                TagId = id,
                DisplayName = cn,
                DisplayNameKey = $"wilde_tag_{id}",
                Category = category,
                PoolWeight = poolWeight,
                CandidateWeight = candWeight,
                CanBeLiked = canLike,
                CanBeDisliked = canDislike,
                LikedPriceBonus = likeBonus,
                DislikedPricePenalty = dislikePenalty,
                LegalRiskClass = 0,
                OppositeTags = opposites != null ? new List<string>(opposites) : new List<string>(),
                FactionLikedWeights = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
                {
                    { "FACTION_LOWER_LEVEL", llLike },
                    { "FACTION_BLACK_MARKET", bmLike },
                    { "FACTION_UPPER_LEVEL", ulLike },
                    { "FACTION_REVOLUTION", revLike }
                },
                FactionDislikedWeights = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
                {
                    { "FACTION_LOWER_LEVEL", llDislike },
                    { "FACTION_BLACK_MARKET", bmDislike },
                    { "FACTION_UPPER_LEVEL", ulDislike },
                    { "FACTION_REVOLUTION", revDislike }
                },
                BuyerRequestLines = req,
                BuyerLikedLines = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    { "default", new List<string> { $"key:wilde_tag_{id}_liked_1" } }
                },
                BuyerDislikedLines = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    { "default", new List<string> { $"key:wilde_tag_{id}_disliked_1" } }
                }
            };
        }

        private static TagConfigEntry BuildL1FlawTag(
            string id, string cn,
            float poolWeight, float candWeight,
            float dislikePenalty, string[] opposites,
            float llDislike, float bmDislike, float ulDislike, float revDislike)
        {
            return new TagConfigEntry
            {
                TagId = id,
                DisplayName = cn,
                DisplayNameKey = $"wilde_tag_{id}",
                Category = "flaw",
                PoolWeight = poolWeight,
                CandidateWeight = candWeight,
                CanBeLiked = false,
                CanBeDisliked = true,
                LikedPriceBonus = null,
                DislikedPricePenalty = dislikePenalty,
                LegalRiskClass = 0,
                OppositeTags = opposites != null ? new List<string>(opposites) : new List<string>(),
                FactionLikedWeights = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase),
                FactionDislikedWeights = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
                {
                    { "FACTION_LOWER_LEVEL", llDislike },
                    { "FACTION_BLACK_MARKET", bmDislike },
                    { "FACTION_UPPER_LEVEL", ulDislike },
                    { "FACTION_REVOLUTION", revDislike }
                },
                BuyerRequestLines = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase),
                BuyerLikedLines = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase),
                BuyerDislikedLines = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    { "default", new List<string> { $"key:wilde_tag_{id}_disliked_1" } }
                }
            };
        }

        private static List<string> MakeKeyList(string prefix, int count)
        {
            var list = new List<string>(Math.Max(1, count));
            for (int i = 1; i <= Math.Max(1, count); i++)
            {
                list.Add($"key:{prefix}_{i}");
            }
            return list;
        }
    }

    public class TagConfigEntry
    {
        [JsonProperty("tag_id")]
        public string TagId { get; set; } = string.Empty;

        [JsonProperty("display_name")]
        public string DisplayName { get; set; } = string.Empty;

        [JsonProperty("display_name_key")]
        public string DisplayNameKey { get; set; } = string.Empty;

        [JsonProperty("description_key")]
        public string DescriptionKey { get; set; } = string.Empty;

        [JsonProperty("category")]
        public string Category { get; set; } = "general";

        [JsonProperty("pool_weight")]
        public float PoolWeight { get; set; } = 1.0f;

        [JsonProperty("candidate_weight")]
        public float CandidateWeight { get; set; } = 1.0f;

        [JsonProperty("can_be_liked")]
        public bool CanBeLiked { get; set; } = true;

        [JsonProperty("can_be_disliked")]
        public bool CanBeDisliked { get; set; } = true;

        [JsonProperty("liked_price_bonus")]
        public float? LikedPriceBonus { get; set; }

        [JsonProperty("disliked_price_penalty")]
        public float? DislikedPricePenalty { get; set; }

        [JsonProperty("legal_risk_class")]
        public int LegalRiskClass { get; set; } = 0;

        [JsonProperty("opposite_tags")]
        public List<string> OppositeTags { get; set; } = new List<string>();

        [JsonProperty("faction_liked_weights")]
        public Dictionary<string, float> FactionLikedWeights { get; set; } = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("faction_disliked_weights")]
        public Dictionary<string, float> FactionDislikedWeights { get; set; } = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("buyer_request_lines")]
        public Dictionary<string, List<string>> BuyerRequestLines { get; set; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("buyer_liked_lines")]
        public Dictionary<string, List<string>> BuyerLikedLines { get; set; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("buyer_disliked_lines")]
        public Dictionary<string, List<string>> BuyerDislikedLines { get; set; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        public void EnsureNonNull()
        {
            OppositeTags ??= new List<string>();
            FactionLikedWeights = FactionLikedWeights != null
                ? new Dictionary<string, float>(FactionLikedWeights, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            FactionDislikedWeights = FactionDislikedWeights != null
                ? new Dictionary<string, float>(FactionDislikedWeights, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            BuyerRequestLines = BuyerRequestLines != null
                ? new Dictionary<string, List<string>>(BuyerRequestLines, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            BuyerLikedLines = BuyerLikedLines != null
                ? new Dictionary<string, List<string>>(BuyerLikedLines, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            BuyerDislikedLines = BuyerDislikedLines != null
                ? new Dictionary<string, List<string>>(BuyerDislikedLines, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        }

        public DispatchTagDefinition ToDefinition(string ownerModId)
        {
            EnsureNonNull();
            return new DispatchTagDefinition
            {
                TagId = TagId,
                DisplayName = DisplayName,
                DisplayNameKey = DisplayNameKey,
                DescriptionKey = !string.IsNullOrWhiteSpace(DescriptionKey) ? DescriptionKey : $"wilde_tag_{TagId}_tip",
                OwnerModId = ownerModId,
                Category = Category,
                PoolWeight = PoolWeight,
                CandidateWeight = CandidateWeight,
                CanBeLiked = CanBeLiked,
                CanBeDisliked = CanBeDisliked,
                LikedPriceBonus = LikedPriceBonus,
                DislikedPricePenalty = DislikedPricePenalty,
                LegalRiskClass = LegalRiskClass,
                OppositeTags = new List<string>(OppositeTags),
                FactionLikedWeights = new Dictionary<string, float>(FactionLikedWeights, StringComparer.OrdinalIgnoreCase),
                FactionDislikedWeights = new Dictionary<string, float>(FactionDislikedWeights, StringComparer.OrdinalIgnoreCase),
                BuyerRequestLines = CopyLineDict(BuyerRequestLines),
                BuyerLikedLines = CopyLineDict(BuyerLikedLines),
                BuyerDislikedLines = CopyLineDict(BuyerDislikedLines)
            };
        }

        private static Dictionary<string, List<string>> CopyLineDict(Dictionary<string, List<string>> src)
        {
            var dst = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            if (src == null) return dst;
            foreach (var kv in src)
            {
                dst[kv.Key] = kv.Value != null ? new List<string>(kv.Value) : new List<string>();
            }
            return dst;
        }
    }
}
