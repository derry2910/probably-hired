# L1 静态状态台账

各行记录实际状态的宿主、范围、现有清理点和守卫。应用进程级常量、只读色值及只作查表的固定数组不列入可变状态。注册失败、缺少卸载操作等情况按现有行为记载。

| 宿主 | 状态 | 生命周期与清理 | 现有守卫 |
|---|---|---|---|
| ModEntry | Instance、ExtensionRegistry、DispatchRegistry | Mod 初始化到进程结束；停用注销自身注册项和原版钩子 | 实例注册标记与宿主可用性检查 |
| WildeModSettings | _initialized、_sectionLocalized | Mod 配置注册后保留至进程结束 | 分别检查注册和本地化一次性标记 |
| WildeBalanceConfig、WildeOccupationConfig、WildeTagPoolConfig | 各自 Current、LoadedSource | 初始化加载，重载时替换；失败重置为对应默认值 | schema、业务校验和异常回退 |
| WildeDimensionConfig | Current、LoadedSource、TagLookup、DimLookup | 配置加载或修改后重建两个查找索引 | Normalize/重建路径和默认回退 |
| WildeEquipmentConfig | Current、LoadedSource、ByItemId、TagSlotOrders | 配置加载或修改后重建两个查找索引 | Normalize/重建路径和默认回退 |
| WildePortraitAnchorConfig | ActiveAnchors | 加载或开新档刷新锚点表 | 可选配置缺失或无效时使用默认行为 |
| WildeSaveRepository | Current、IsLoaded、IsDirty | 新档重建，读档替换；保存成功清 dirty | 活跃存档与脏状态检查 |
| WildeEmployeeContainerService | UiBindings、PendingCandidates、LastUseFeedbackTimes | 员工箱使用和候选会话；读档、新档调用 ClearSessionCaches | 对象有效性、候选 ID 与反馈节流时间 |
| WildeLifeSupportService | DispenserBindings | 发放机实例 UI 缓存；读档、新档调用 ClearSessionCaches | 物品和 UI 对象有效性 |
| WildeClientOperationsService | ActiveBuyerOrders、ActiveRecruitOffers、ActiveQuoteOverrides、BarterContractCandidates、_pendingAcceptedBarterContainer、_pendingAcceptedBarterCandidate、LegacyBridgeTagDisplayNames | 交易与候选会话；读档、新档 ClearSessionCaches，另有离场、成交及清桌清理 | 客户、物品、员工与台面归属检查 |
| WildeClientOperationsService | _lastReturnInjectDay、_lastNormalInjectDay、_lastRenewalInjectDay、QueuedReturnEmployeeIds | 按日注入和待归还队列；读档、新档 ClearSessionCaches，归还周期另清队列 | 游戏日和员工 ID 去重 |
| WildeClientOperationsService | _useL1TemplateForNextBuyer | 签发下一张订单期间；调用结束 finally 恢复旧值 | 仅常规 L1 入口临时开启 |
| WildeClientOperationsService | CustomReturnDialogueResolver | 跨 Mod 注册回归台词委托；子 Mod OnEnable 注册、OnDisable 置空 | 异常隔离回退默认台词 |
| WildeCompanionVisualService | _companionActive、_sec1Used、_sec2Used、_origSec1Sprite、_origSec2Sprite、_origSec1Id、_origSec2Id、_holdLeaveUntilRealtime | 客户伴随立绘会话；清逮捕状态、读档、新档 ClearAndRestoreSecSlots | 活动标记与对象、时间检查 |
| WildeDailyBriefing | Entries、_totalCreditsDelta、_totalReputationDelta、_inNightlyPipeline | BeginNightlyReport 初始化，FlushToNightLog 结清 | 管线标记区分日间日志和夜间汇总 |
| WildeNativeTradePatches | _harmony、_gunReqRowMethod | Install 注册；Uninstall 按 Owner 卸载并清 _harmony，_gunReqRowMethod 由下次 Install 覆盖 | 防重复安装、反射目标存在检查 |
| WildeSupplyAndVendorService | _lootTablesRegistered | 供货表注册到停用；ResetLootTableRegistrationFlag 复位 | 一次性注册标记 |
| WildeStarterAndSanyeService | _scenarioRegistered、_cachedSanyeSprite | 开局方案卸载时复位；头像缓存按贴图替换 | 注册标记与贴图身份 |
| WildeTechTree | _registered | 科技树注册与停用注销 | 注册标记及加载入口重绑 |
| WildeDossierPanel | _loggedTitleHeight、_cachedPillSliced、PortraitHeadAnchorCache、LoggedPortraitDiagSprites | 标题和九宫图按进程缓存；头像缓存读档、新档清理 | 首次日志守卫、Unity 对象有效性 |
| WildeEmployeeManualUI | _hostObject、_instance | 面板按需创建，Close 仅关闭窗口，停用调用 TearDown 销毁宿主 | Unity 有效对象及实例检查 |
| WildeToast | _activeToken、_overlayToastActive、_overlayCoroutine、_overlayHost、_fallbackCoroutine | 提示递增令牌，历次提示替换协程或由协程完成后释放可见状态 | 令牌、宿主和可见状态检查 |
