using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace AIBridge
{
    /// <summary>
    /// Routes API requests to game state reads / actions.
    /// Always executed on the Unity main thread (via BridgeBehaviour.Update).
    /// Uses public game types and literal-name private field lookups.
    /// </summary>
    public static class ApiHandlers
    {
        private static readonly FieldInfo clientGridInvField =
            typeof(StoreClientInstance).GetField("gridInv",
                BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly FieldInfo storeGridInvField =
            typeof(PlayerStore).GetField("gridInv",
                BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly FieldInfo endingIdField =
            typeof(GameOverUIManager).GetField("endingId",
                BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly FieldInfo labelEditorItemField =
            typeof(LabelerUIManager).GetField("curItem",
                BindingFlags.NonPublic | BindingFlags.Instance);

        private static EndOfDayUIManager confirmedSleepPanel;
        private static int confirmedSleepDay;

        private static bool SleepConfirmationPending(EndOfDayUIManager panel)
        {
            return panel != null && panel == confirmedSleepPanel
                && confirmedSleepDay == StoreStation.Instance.dayCounter;
        }

        private static bool CanVisitDumpingGround(PlayerStore store, MapUIManager map, AfterhourLocation location)
        {
            var dayEnd = EndOfDayUIManager.Instance;
            return store.storeState == PlayerStore.StoreState.CLOSED && store.isAfterhoursIntroduced
                && !map.IsOutside && !map.IsInTransit && location != null && location.IsAvailable()
                && dayEnd != null && !dayEnd.IsOpen && !SleepConfirmationPending(dayEnd)
                && store.lastAfterhourOutingDay != StoreStation.Instance.dayCounter;
        }

        /// <summary>All player-owned grids: the store inventory plus the private gridInv.</summary>
        private static IEnumerable<GameGridInventory> GetPlayerGrids(PlayerStore ps)
        {
            GameGridInventory store = null;
            try { store = ps.GetStoreInventory(); } catch { }
            if (store != null) yield return store;

            GameGridInventory grid = null;
            try { grid = storeGridInvField?.GetValue(ps) as GameGridInventory; } catch { }
            if (grid != null && !ReferenceEquals(grid, store)) yield return grid;
        }

        /// <summary>
        /// Items directly in an inventory plus everything reachable through
        /// child storages (containers like the storage box hold their own grids).
        /// </summary>
        private static IEnumerable<GameItem> EnumerateItemsRecursive(GraphNodeStorage node, int depth)
        {
            if (node == null || depth > 10) yield break;
            var inv = node as GameInventory;
            if (inv != null)
            {
                List<GameItem> items = null;
                try { items = inv.childItems; } catch { }
                if (items != null)
                    foreach (var item in items)
                        if (item != null) yield return item;
            }
            List<GraphNodeStorage> children = null;
            try { children = node.children; } catch { }
            if (children != null)
                foreach (var child in children)
                    foreach (var item in EnumerateItemsRecursive(child, depth + 1))
                        yield return item;

            // items inside containers: an item can itself parent storages
            if (inv != null)
            {
                List<GameItem> items2 = null;
                try { items2 = inv.childItems; } catch { }
                if (items2 != null)
                    foreach (var item in items2)
                    {
                        if (item == null) continue;
                        List<GraphNodeStorage> itemKids = null;
                        try { itemKids = item.children; } catch { }
                        if (itemKids != null)
                            foreach (var k in itemKids)
                                foreach (var sub in EnumerateItemsRecursive(k, depth + 1))
                                    yield return sub;
                    }
            }
        }

        /// <summary>
        /// All items the player owns, from the ItemTracker registry
        /// (inventories are plain C# objects with no scene presence, so we
        /// track GameItem.Create instead).
        /// The registry survives scene loads, so after every save load the
        /// same logical item (stable uniqueID) appears once per session load.
        /// Dedupe by uid, preferring an instance still reachable from the
        /// current inventory graphs / counter zones.
        /// </summary>
        private static IEnumerable<GameItem> GetAllPlayerItems(PlayerStore ps)
        {
            var reachable = new HashSet<GameItem>();
            foreach (var grid in GetPlayerGrids(ps))
                foreach (var it in EnumerateItemsRecursive(grid, 0))
                    if (it != null) reachable.Add(it);
            try
            {
                var emp = EmporiumEntry.Instance;
                if (emp != null)
                    foreach (var zone in new GameInventory[] {
                        emp.frontInvinvElement, emp.backInvinvElement,
                        emp.backInvinvElementCounter, emp.invElement,
                        emp.showcaseElement, emp.responseInventory })
                    {
                        if (zone == null) continue;
                        List<GameItem> zl = null;
                        try { zl = zone.childItems; } catch { }
                        if (zl != null)
                            foreach (var it in zl)
                                if (it != null) reachable.Add(it);
                    }
            }
            catch { }

            var byUid = new Dictionary<int, GameItem>();
            foreach (var item in ItemTracker.All())
            {
                if (item == null) continue;
                bool owned;
                try { owned = ps.IsPlayerOwnThisItem(item.identifier); }
                catch { continue; }
                if (!owned) continue;
                int uid;
                try { uid = item.GetUniqueID(); } catch { continue; }
                GameItem cur;
                if (!byUid.TryGetValue(uid, out cur)) byUid[uid] = item;
                else if (!reachable.Contains(cur) && reachable.Contains(item)) byUid[uid] = item;
            }
            return byUid.Values;
        }

        public static (int, string) Dispatch(BridgeRequest req)
        {
            switch (req.Path)
            {
                case "api/state": return Ok(BuildState());
                case "api/inventory": return Ok(BuildInventory());
                case "api/client": return Ok(BuildClient());
                case "api/queue": return Ok(BuildQueue());
                case "api/bargain": return Ok(BuildBargain());
                case "api/dialogue": return Ok(BuildDialogue());
                case "api/newgame": return Ok(BuildNewGame());
                case "api/day_summary": return Ok(BuildDaySummary());
                case "api/save_status": return Ok(BuildSaveStatus());
                case "api/events": return Ok(BuildEvents());
                case "api/calendar": return Ok(BuildCalendar());
                case "api/wanted": return Ok(BuildWanted());
                case "api/commissions": return Ok(BuildCommissions());
                case "api/equipment": return Ok(BuildEquipment());
                case "api/sale_interests": return Ok(BuildSaleInterests());
                case "api/label_editor": return Ok(BuildLabelEditor());
                case "api/security_record": return Ok(BuildSecurityRecord());
                // Same in-game implementation as the "mod-scan ai_bridge" console command.
                case "api/modscan": return Ok(new JObject { ["mod"] = "ai_bridge", ["report"] = ModSecurityDebug.Scan("ai_bridge") });
                case "api/debug/inventory": return Ok(BuildDebugInventory());
                case "api/debug/grids": return Ok(BuildDebugGrids());
                case "api/debug/zones": return Ok(BuildDebugZones());
                case "api/action":
                    if (req.Method != "POST") return (405, Err("POST required"));
                    return DoAction(req.Body);
                default:
                    return (404, Err("unknown endpoint"));
            }
        }

        // ---------- state ----------

        private static JObject BuildState()
        {
            var o = new JObject();
            // The main-menu scene contains a DUMMY PlayerStore (cash 0,
            // runNumber 0), so IsInstanceExist alone cannot tell "in a run".
            // The scene name can: the menu scene hosts MainMenuUIController.
            string scene = null;
            try { scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name; } catch { }
            o["scene"] = scene;
            var gameOver = GameOverUIManager.Instance;
            if (gameOver != null && gameOver.IsShowing)
            {
                o["ending"] = new JObject
                {
                    ["id"] = endingIdField?.GetValue(gameOver) as string,
                    ["reason"] = gameOver.reason != null ? gameOver.reason.text : null,
                    ["description"] = gameOver.description != null ? gameOver.description.text : null
                };
            }
            bool inMenu = MainMenuUIController.Instance != null;
            bool hasRun = PlayerStore.IsInstanceExist() && !inMenu;
            o["hasRun"] = hasRun;
            if (!hasRun) return o;

            var ps = PlayerStore.Instance;
            o["storeName"] = ps.storeName;
            o["playerName"] = ps.playerName;
            o["startScenarioId"] = ps.startScenarioId;
            o["difficultyId"] = ps.difficultyId;
            o["storeState"] = Safe(() => ps.storeState.ToString());
            o["displayCaseIntroduced"] = ps.isDisplayCaseIntroduced;
            o["cash"] = Safe(() => ps.GetCash());
            o["wildFavor"] = ps.wildFavor;
            o["dayUntilRent"] = ps.dayUntilRent;
            o["rentValue"] = ps.rentValue;
            o["dayUntilLoan"] = ps.dayUntilLoan;
            o["loanValue"] = ps.loanValue;
            o["nextPaymentAmount"] = ps.isPayingMortgage ? ps.mortgageWeeklyPayment
                : ps.IsPayingRent() ? ps.GetRentValue() : 0;
            o["isPayingRent"] = ps.IsPayingRent();
            o["isPayingMortgage"] = ps.isPayingMortgage;
            o["propertyPaid"] = ps.IsPropertyPaid;
            o["propertyBoughtAt"] = ps.IsPropertyPaid ? (int?)ps.propertyBoughtAt : null;
            o["mortgagePaymentsRemaining"] = ps.isPayingMortgage ? (int?)ps.mortgageWeekLeft : null;
            o["propertyCashPrice"] = Safe(() => ps.GetStoreBuyPrice(false));
            o["remainingMortgagePaymentsValue"] = ps.isPayingMortgage
                ? Math.Max(0, ps.mortgageWeekLeft) * (long)ps.mortgageWeeklyPayment : 0L;
            o["runNumber"] = ps.runNumber;
            o["attractiveness"] = Safe(() => ps.GetCurrentStoreAttractiveness());
            o["totalEstimatedValue"] = Safe(() => ps.GetTotalEstimatedValue());
            o["clientQueueCount"] = Safe(() => ps.GetClientInQueueCount());
            o["clientPresent"] = Safe(() => ps.IsClientPresent());
            o["canNextClient"] = Safe(() => ps.CanNextClient());
            o["canEndDay"] = Safe(() => ps.CanEndDay());
            o["canDismissClient"] = Safe(() => ps.CanDismissCurrentClient());
            if (ps.storeState == PlayerStore.StoreState.CLOSED && MapUIManager.Instance != null)
            {
                var map = MapUIManager.Instance;
                var dumpingGround = ModHelper.GetAfterhourLocation("dumping_ground");
                bool atDumpingGround = map.Current?.Id == "dumping_ground";
                o["afterhours"] = new JObject
                {
                    ["outside"] = map.IsOutside,
                    ["inTransit"] = map.IsInTransit,
                    ["atDumpingGround"] = atDumpingGround,
                    ["canVisitDumpingGround"] = CanVisitDumpingGround(ps, map, dumpingGround),
                    ["canSearch"] = atDumpingGround && !map.IsInTransit && ScavHelper.CanScavenge(),
                    ["searchesLeft"] = atDumpingGround ? ScavHelper.GetScavTimeLeft() : 0,
                    ["minorInjuryChance"] = atDumpingGround ? ScavHelper.GetMinorWoundChance() : 0,
                    ["majorInjuryChance"] = atDumpingGround ? ScavHelper.GetMajorWoundChance() : 0
                };
            }
            o["dialogueActive"] = Safe(() =>
            {
                var dm = DialogUIManager.Instance;
                // a pending choice reports IsCurrentDialogEnd()==true
                return (object)(dm != null && dm.currentDialog != null
                                && (!dm.IsCurrentDialogEnd() || dm.IsChoice()));
            });

            try
            {
                var date = StoreDate.GetDateToday();
                o["date"] = $"{date.year}-{date.month:D2}-{date.day:D2}";
            }
            catch { /* date system not up yet */ }
            // StoreDate.today is often null mid-run; days completed is a
            // reliable proxy for "which day is it" (one entry per sleep).
            o["daysElapsed"] = Safe(() => ps.runStats != null && ps.runStats.netWorthByDay != null
                ? ps.runStats.netWorthByDay.Count : 0);

            var reps = new JObject();
            try
            {
                reps["lowerLevel"] = StoreReputation.GetLLReputation();
                reps["upperLevel"] = StoreReputation.GetULReputation();
                reps["security"] = StoreReputation.GetSecReputation();
                reps["blackMarket"] = StoreReputation.GetBMReputation();
                reps["revolution"] = StoreReputation.GetRevReputation();
            }
            catch { }
            o["reputation"] = reps;

            try
            {
                if (ps.IsClientPresent())
                    o["currentClient"] = BuildClientSummary(ps);
            }
            catch (Exception e) { o["currentClientError"] = e.Message; }

            try
            {
                var negItem = ps.GetCurrentlyNegociatedItem();
                if (negItem != null)
                    o["negotiatedItem"] = ItemToJson(negItem);
            }
            catch { /* negotiation system not up yet */ }

            return o;
        }

        private static JObject BuildSaveStatus()
        {
            if (!PlayerStore.IsInstanceExist() || MainMenuUIController.Instance != null)
                return new JObject { ["hasRun"] = false };

            var ps = PlayerStore.Instance;
            var status = ReadSlotStatus(ps.saveSlotId);
            status["hasRun"] = true;
            status["runNumber"] = ps.runNumber;
            return status;
        }

        private static JObject ReadSlotStatus(int slot)
        {
            string path = SaveFiles.AbsolutePath(SaveFiles.Slot(slot));
            string reason;
            bool intact = SaveFiles.IsSaveFileIntact(path, out reason);
            var status = new JObject
            {
                ["slot"] = slot,
                ["intact"] = intact
            };
            if (!intact)
            {
                status["detail"] = reason;
                return status;
            }

            try
            {
                // Read the same keys and preview the game writes. Avoid IndexLoad here:
                // on an index error its recovery path can modify files.
                status["hasSaveKeys"] = ES3.KeyExists("playerStore", path)
                    && ES3.KeyExists("storeStation", path);
                var preview = ES3.Load("preview_" + slot, SaveFiles.Index, default(SavePreviewData));
                if (preview != null)
                {
                    status["savedDay"] = preview.dayCount;
                    status["savedCash"] = preview.credit;
                    status["startScenarioId"] = preview.startScenarioId;
                    status["startName"] = preview.startName;
                }
            }
            catch (Exception e)
            {
                status["detail"] = e.Message;
            }
            return status;
        }

        private static JObject BuildInventory()
        {
            var items = new JArray();
            if (PlayerStore.IsInstanceExist())
            {
                var emp = EmporiumEntry.Instance;
                var showcase = emp?.showcaseElement?.childItems;
                var selectable = new HashSet<GameItem>();
                if (emp != null)
                    foreach (var grid in NegotiationSources(emp))
                        if (grid?.childItems != null) selectable.UnionWith(grid.childItems);
                foreach (var item in GetAllPlayerItems(PlayerStore.Instance))
                {
                    var row = ItemToJson(item);
                    row["displayed"] = showcase != null && showcase.Contains(item);
                    row["selectableByUid"] = selectable.Contains(item);
                    row["inPlayerInventory"] = emp?.invElement?.childItems?.Contains(item) == true;
                    items.Add(row);
                }
            }
            return new JObject { ["items"] = items, ["count"] = items.Count };
        }

        private static GameInventory[] NegotiationSources(EmporiumEntry emp) => new GameInventory[]
        {
            emp.frontInvinvElement, emp.invElement, emp.backInvinvElementCounter,
            emp.backInvinvElement, emp.showcaseElement
        };

        private static GameItem FindOwnedItem(EmporiumEntry emp, int uid) =>
            emp.GetAllOwnedItems().FirstOrDefault(item => item != null && item.GetUniqueID() == uid);

        private static GameItem GetLabelEditorItem(LabelerUIManager editor)
        {
            if (editor == null || editor.panel == null || !editor.panel.activeInHierarchy)
                return null;
            var item = labelEditorItemField?.GetValue(editor) as GameItem;
            var emp = EmporiumEntry.Instance;
            return item != null && emp != null && ReferenceEquals(FindOwnedItem(emp, item.GetUniqueID()), item)
                ? item : null;
        }

        private static JObject BuildLabelEditor()
        {
            var editor = LabelerUIManager.Instance;
            var item = GetLabelEditorItem(editor);
            if (item == null) return new JObject { ["open"] = false };
            var fields = new JArray();
            foreach (var element in editor.verticalLayoutGroup.GetComponentsInChildren<LabelerElement>())
            {
                string category = element.GetCategory();
                var conditions = ItemConditionList.conditionLookup[category];
                fields.Add(new JObject
                {
                    ["category"] = category,
                    ["selected"] = element.GetSelectedConditionIdentifier(),
                    ["choices"] = new JArray(conditions.Select((condition, index) => new JObject
                    {
                        ["id"] = condition.identifier,
                        ["text"] = element.dropdown.options[index].text,
                        ["valueModifier"] = condition.modValue
                    }))
                });
            }
            return new JObject { ["open"] = true, ["uid"] = item.GetUniqueID(), ["fields"] = fields };
        }

        private static JObject BuildSecurityRecord()
        {
            if (!PlayerStore.IsInstanceExist() || MainMenuUIController.Instance != null)
                return new JObject { ["available"] = false };
            var store = PlayerStore.Instance;
            var security = store.secData;
            if (security == null) return new JObject { ["available"] = false };
            return new JObject
            {
                ["available"] = true,
                ["introduced"] = store.isSecurityRecordIntroduced,
                ["evidenceLevel"] = security.evidenceLevel,
                ["crimeCount"] = security.GetCrimeCount(),
                ["totalCrimeValue"] = security.GetTotalCrimeValue(),
                ["projectedSentence"] = security.GetProjectedSentence()
            };
        }

        private static JObject BuildEquipment()
        {
            var rows = new JArray();
            var emp = EmporiumEntry.Instance;
            if (emp != null && MainMenuUIController.Instance == null)
            {
                foreach (var unit in emp.GetAllOwnedItems().Where(item => item?.identifier == "ras"))
                {
                    var tank = MachineRAS.GetTankGrid(unit);
                    if (tank == null) continue;
                    var water = MachineRAS.GetWaterSlot(unit)?.childItem;
                    var feed = MachineRAS.GetDispenserSlot(unit)?.childItem;
                    var stock = new JArray();
                    int looseFeedKcal = 0;
                    foreach (var item in tank.childItems)
                    {
                        var row = ItemToJson(item);
                        if (AquacultureHelper.GetSpecies(item) != null)
                        {
                            row["liveStock"] = AquacultureHelper.IsLiveStock(item);
                            row["stage"] = AquacultureHelper.GetStage(item).ToString();
                            row["weightGrams"] = AquacultureHelper.GetWeightGrams(item);
                            row["health"] = AquacultureHelper.GetHealth(item);
                            row["hunger"] = AquacultureHelper.GetHunger(item);
                            row["waterNeedMl"] = AquacultureHelper.GetWaterNeedMl(item);
                        }
                        if (IndustrialFishFeedHelper.IsFeed(item))
                            looseFeedKcal += IndustrialFishFeedHelper.GetKcal(item);
                        stock.Add(row);
                    }
                    rows.Add(new JObject
                    {
                        ["uid"] = unit.GetUniqueID(),
                        ["id"] = unit.identifier,
                        ["hasWater"] = MachineRAS.HasWater(unit),
                        ["readyForCycle"] = MachineRAS.IsWorthRunning(unit),
                        ["waterUid"] = water?.GetUniqueID(),
                        ["waterMl"] = water != null ? AquacultureHelper.GetWaterMl(water) : 0,
                        ["waterCapacityMl"] = water != null ? WaterHelper.GetTotalCapacityML(water) : 0,
                        ["waterNeededMl"] = AquacultureHelper.GetTotalWaterNeedMl(tank),
                        ["wastePercent"] = water != null ? AquacultureHelper.GetWastePercent(water) : 0,
                        ["dispenserUid"] = feed?.GetUniqueID(),
                        ["looseFeedKcal"] = looseFeedKcal,
                        ["tank"] = stock
                    });
                }
            }
            return new JObject { ["machines"] = rows };
        }

        private static JObject BuildClient()
        {
            if (!PlayerStore.IsInstanceExist() || !PlayerStore.Instance.IsClientPresent())
                return new JObject { ["present"] = false };
            return BuildClientSummary(PlayerStore.Instance);
        }

        private static JObject BuildSaleInterests()
        {
            var result = new JObject { ["current"] = JValue.CreateNull(), ["waiting"] = new JArray() };
            var emp = EmporiumEntry.Instance;
            if (emp == null || !PlayerStore.IsInstanceExist() || MainMenuUIController.Instance != null)
                return result;
            var ps = PlayerStore.Instance;
            var items = NegotiationSources(emp)
                .Where(grid => grid != null).SelectMany(grid => grid.childItems)
                .Where(item => item != null && GeneralHelper.IsItemOwned(item))
                .GroupBy(item => item.GetUniqueID()).Select(group => group.First()).ToList();

            JObject Describe(StoreClient client)
            {
                var row = new JObject { ["id"] = client.identifier, ["intent"] = client.clientIntent.ToString(),
                    ["budget"] = Safe(() => client.GetBudget()) };
                AddBuyingDemand(row, client);
                row["acceptedUids"] = new JArray(items.Where(item => client.IsClientBuyingThisItem(item))
                    .Select(item => item.GetUniqueID()));
                return row;
            }

            var current = ps.currentClientInstance?.GetClientBlueprint();
            if (ps.IsClientPresent() && current != null && current.IsClientBuying())
                result["current"] = Describe(current);
            var manager = ps.storeClientManager;
            if (manager != null)
                result["waiting"] = new JArray(manager.GetClientStack().Where(client => client != null && client.IsClientBuying())
                    .Select(Describe));
            return result;
        }

        // Bargain option availability + success odds for the current client.
        // Type direction (verified in IL): Discount/Markup apply when the client
        // is BUYING from the player; BuyingMarkup/BuyingDiscount when the client
        // is SELLING to the player.
        private static readonly int[] BargainPercents = { 5, 10, 15, 20, 25, 30 };

        private static JObject BuildBargain()
        {
            var o = new JObject { ["available"] = false };
            var bm = BargainUIManager.Instance;
            if (bm == null) { o["error"] = "bargain manager not available"; return o; }
            try
            {
                o["available"] = true;
                o["clientBuying"] = Safe(() => (object)(PlayerStore.IsInstanceExist()
                    && PlayerStore.Instance.currentClientInstance != null
                    && PlayerStore.Instance.currentClientInstance.GetClientBlueprint() != null
                    && PlayerStore.Instance.currentClientInstance.GetClientBlueprint().IsClientBuying()));
                o["clientSelling"] = Safe(() => (object)(PlayerStore.IsInstanceExist()
                    && PlayerStore.Instance.currentClientInstance != null
                    && PlayerStore.Instance.currentClientInstance.GetClientBlueprint() != null
                    && PlayerStore.Instance.currentClientInstance.GetClientBlueprint().IsClientSelling()));

                JObject Opt(string name, Func<bool> can, BargainType type)
                {
                    var opt = new JObject { ["can"] = Safe(() => (object)can()) };
                    var chances = new JObject();
                    var leave = new JObject();
                    foreach (int p in BargainPercents)
                    {
                        chances[p.ToString()] = Safe(() => (object)bm.GetBargainSuccessChance(type, p));
                        leave[p.ToString()] = Safe(() => (object)bm.GetBargainLeaveChance(type, p));
                    }
                    opt["successChance"] = chances;
                    opt["leaveChance"] = leave;
                    return opt;
                }

                o["discount"] = Opt("discount", bm.CanOfferDiscount, BargainType.Discount);
                o["markup"] = Opt("markup", bm.CanOfferMarkup, BargainType.Markup);
                o["buying_markup"] = Opt("buying_markup", bm.CanOfferBuyingMarkup, BargainType.BuyingMarkup);
                o["buying_discount"] = Opt("buying_discount", bm.CanDemandBuyingDiscount, BargainType.BuyingDiscount);
                o["blackmail"] = new JObject
                {
                    ["can"] = Safe(() => (object)bm.CanBlackmail()),
                    ["successChance"] = new JObject { ["0"] = Safe(() => (object)bm.GetBargainSuccessChance(BargainType.Blackmail, 0)) }
                };
                o["threaten"] = new JObject
                {
                    ["can"] = Safe(() => (object)bm.CanThreatenAug()),
                    ["successChance"] = new JObject { ["0"] = Safe(() => (object)bm.GetBargainSuccessChance(BargainType.Threaten, 0)) }
                };
            }
            catch (Exception e) { o["error"] = e.Message; }
            return o;
        }

        // Current dialogue state + the line being shown, so an agent can
        // read and advance conversations without any screen interaction.
        private static JObject BuildDialogue()
        {
            var o = new JObject { ["active"] = false };
            var dm = DialogUIManager.Instance;
            if (dm == null) { o["error"] = "dialogue manager not available"; return o; }
            try
            {
                // isConversationActiveFlag proved unreliable (stays 0 during
                // real conversations); a dialog with text that hasn't ended
                // is the practical definition of "active".
                // NB: a dialog WAITING FOR A CHOICE reports IsCurrentDialogEnd
                // == true (observed at the landlord's rent collection), so a
                // pending choice still counts as active.
                bool end = false;
                bool isChoice = false;
                try { end = dm.IsCurrentDialogEnd(); } catch { }
                try { isChoice = dm.IsChoice(); } catch { }
                o["active"] = dm.currentDialog != null && (!end || isChoice);
                o["waitingAdvance"] = dm.isWaitingForManualAdvance;
                o["skipping"] = dm.isSkipCurrentDialog;
                o["isEnd"] = Safe(() => (object)dm.IsCurrentDialogEnd());
                o["isChoice"] = isChoice;
                var dlg = dm.currentDialog;
                if (dlg != null)
                {
                    string txt = null, ttl = null;
                    // text/plainText are RichTextBuilder; ToString() yields the line.
                    try { ttl = dlg.title != null ? dlg.title.ToString() : null; } catch { }
                    try
                    {
                        var pt = dlg.plainText != null ? dlg.plainText.ToString() : null;
                        txt = !string.IsNullOrEmpty(pt) ? pt
                            : (dlg.text != null ? dlg.text.ToString() : null);
                    }
                    catch { }
                    // strip rich-text tags (<u><b>...) for clean AI consumption
                    if (ttl != null) ttl = System.Text.RegularExpressions.Regex.Replace(ttl, "<[^>]+>", "");
                    if (txt != null) txt = System.Text.RegularExpressions.Regex.Replace(txt, "<[^>]+>", "");
                    o["title"] = ttl;
                    o["text"] = txt;
                    // Strongly typed tuple access: computed reflection is refused by the Workshop scanner.
                    try
                    {
                        var choicesArr = new JArray();
                        if (dlg.choices != null)
                        {
                            int ci = 0;
                            foreach (var c in dlg.choices)
                            {
                                string ct = c.Item2?.plainText?.ToString();
                                if (ct != null) ct = System.Text.RegularExpressions.Regex.Replace(ct, "<[^>]+>", "");
                                bool enabled = true;
                                try { enabled = dlg.IsChoiceEnabledAt(ci); } catch { }
                                choicesArr.Add(new JObject
                                {
                                    ["index"] = ci,
                                    ["text"] = ct,
                                    ["enabled"] = enabled
                                });
                                ci++;
                            }
                        }
                        o["choices"] = choicesArr;
                    }
                    catch { }
                }
            }
            catch (Exception e) { o["error"] = e.Message; }
            return o;
        }

        private static string StripTags(string s)
        {
            return s == null ? null : System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
        }

        // ---------- new game ----------

        private static JObject BuildNewGame()
        {
            var o = new JObject();
            o["inMainMenu"] = MainMenuUIController.Instance != null;
            o["difficulties"] = new JArray();
            o["perks"] = new JArray();
            o["scenarios"] = new JArray();
            try
            {
                o["scenarios"] = new JArray(StartingScenario.GetVisible().Select(s => new JObject
                {
                    ["id"] = s.id,
                    ["title"] = StripTags(s.GetTitle()),
                    ["canStart"] = s.CanStart(),
                    ["skipIntro"] = s.skipIntro
                }));
            }
            catch (Exception e) { o["scenariosError"] = e.Message; }
            try
            {
                var diffs = new JArray();
                foreach (var d in Difficulty.GetAll())
                {
                    diffs.Add(new JObject
                    {
                        ["id"] = d.id,
                        ["title"] = StripTags(d.GetTitle()),
                        ["subtitle"] = StripTags(d.GetSubtitle()),
                        ["hardMode"] = d.IsAtLeast(Difficulty.HARD)
                    });
                }
                o["difficulties"] = diffs;
            }
            catch (Exception e) { o["difficultiesError"] = e.Message; }
            try
            {
                var perks = new JArray();
                foreach (var p in StartingPerkList.AllPerkDefinitionsWithMods())
                {
                    perks.Add(new JObject
                    {
                        ["id"] = p.id,
                        ["cost"] = p.cost,
                        ["maxSlot"] = p.maxSlot,
                        ["type"] = p.type.ToString(),
                        ["name"] = StripTags(p.GetLocalizedDisplayName()),
                        ["description"] = StripTags(p.GetLocalizedDescription()),
                        ["incompatiblePerks"] = p.incompatiblePerks != null
                            ? new JArray(p.incompatiblePerks) : new JArray()
                    });
                }
                o["perks"] = perks;
            }
            catch (Exception e) { o["perksError"] = e.Message; }
            try
            {
                var ngd = NewGameData.Instance;
                if (ngd != null)
                {
                    o["current"] = new JObject
                    {
                        ["difficultyId"] = ngd.difficultyId,
                        ["scenarioId"] = ngd.startScenarioId,
                        ["skipIntro"] = ngd.skipIntro,
                        ["endlessMode"] = ngd.endlessMode,
                        ["traits"] = ngd.startingPerks != null
                            ? new JArray(ngd.startingPerks.Select(p => p.id)) : new JArray()
                    };
                }
            }
            catch { }
            return o;
        }

        // ---------- day summary (end-of-day P&L) ----------

        // Dump the item ids sitting in every counter zone (debugging the
        // exact semantics of each EmporiumEntry inventory element).
        private static JObject BuildDebugZones()
        {
            var o = new JObject();
            var emp = EmporiumEntry.Instance;
            if (emp == null) { o["error"] = "no emporium"; return o; }
            void Dump(string name, GameInventory grid)
            {
                var arr = new JArray();
                try
                {
                    if (grid != null && grid.childItems != null)
                        foreach (var it in grid.childItems)
                            if (it != null)
                                arr.Add(new JObject
                                {
                                    ["id"] = it.identifier,
                                    ["baseValue"] = Safe(() => it.GetBaseValue()),
                                    ["owned"] = PlayerStore.IsInstanceExist() &&
                                                PlayerStore.Instance.IsPlayerOwnThisItem(it.identifier)
                                });
                }
                catch (Exception e) { o[name + "Error"] = e.Message; }
                o[name] = arr;
            }
            Dump("frontInv", emp.frontInvinvElement);
            Dump("backInv", emp.backInvinvElement);
            Dump("backCounter", emp.backInvinvElementCounter);
            Dump("playerInv", emp.invElement);
            Dump("showcase", emp.showcaseElement);
            Dump("response", emp.responseInventory);
            return o;
        }

        private static JObject BuildDaySummary()
        {
            var o = new JObject();
            if (!PlayerStore.IsInstanceExist()) { o["error"] = "no run loaded"; return o; }
            var ps = PlayerStore.Instance;
            o["cash"] = Safe(() => ps.GetCash());
            try { var date = StoreDate.GetDateToday(); o["date"] = $"{date.year}-{date.month:D2}-{date.day:D2}"; } catch { }
            o["storeState"] = Safe(() => ps.storeState.ToString());
            o["endOfDayUIOpen"] = Safe(() => (object)(EndOfDayUIManager.Instance != null && EndOfDayUIManager.Instance.IsOpen));
            try
            {
                var rs = ps.runStats;
                if (rs != null)
                {
                    o["stats"] = new JObject
                    {
                        ["salesToday"] = rs.salesToday,
                        ["totalSales"] = rs.totalSales,
                        ["itemsSold"] = rs.itemsSold,
                        ["stockSpent"] = rs.stockSpent,
                        ["rentPaid"] = rs.rentPaid,
                        ["powerSpent"] = rs.powerSpent,
                        ["janitorialSpent"] = rs.janitorialSpent,
                        ["insuranceSpent"] = rs.insuranceSpent,
                        ["vendingIncome"] = rs.vendingIncome,
                        ["customersServed"] = rs.customersServed,
                        ["bestDaySales"] = rs.bestDaySales,
                        ["bestDay"] = rs.bestDay,
                        ["biggestSaleItem"] = rs.biggestSaleItem,
                        ["biggestSaleValue"] = rs.biggestSaleValue,
                        ["netWorthByDay"] = rs.netWorthByDay != null ? new JArray(rs.netWorthByDay) : null,
                        ["creditsByDay"] = rs.creditsByDay != null ? new JArray(rs.creditsByDay) : null
                    };
                }
            }
            catch (Exception e) { o["statsError"] = e.Message; }
            var services = new JArray();
            int nightly = 0;
            try
            {
                foreach (var s in ps.storeService)
                {
                    if (s == null) continue;
                    if (s.unlocked && s.isUsing) nightly += s.cost;
                    services.Add(new JObject
                    {
                        ["id"] = s.id,
                        ["name"] = s.displayName,
                        ["cost"] = s.cost,
                        ["unlocked"] = s.unlocked,
                        ["onCooldown"] = s.IsOnCooldown(),
                        ["isUsing"] = s.isUsing,
                        ["mandatory"] = s.isMandatory
                    });
                }
            }
            catch (Exception e) { o["servicesError"] = e.Message; }
            o["services"] = services;
            o["nightlyServiceCost"] = nightly;
            o["rentDueInDays"] = ps.dayUntilRent;
            o["rentValue"] = ps.rentValue;
            o["loanDueInDays"] = ps.dayUntilLoan;
            o["loanValue"] = ps.loanValue;
            return o;
        }

        private static JObject BuildQueue()
        {
            var o = new JObject();
            if (!PlayerStore.IsInstanceExist()) { o["queue"] = new JArray(); return o; }
            var arr = new JArray();
            try
            {
                var mgr = PlayerStore.Instance.storeClientManager;
                if (mgr != null)
                {
                    foreach (var client in mgr.GetClientStack())
                    {
                        if (client == null) continue;
                        var entry = new JObject
                        {
                            ["name"] = client.displayName,
                            ["id"] = client.identifier,
                            ["faction"] = client.clientFaction,
                            ["intent"] = client.clientIntent.ToString()
                        };
                        if (client.IsClientBuying())
                        {
                            entry["budget"] = Safe(() => client.GetBudget());
                            AddBuyingDemand(entry, client);
                        }
                        arr.Add(entry);
                    }
                }
            }
            catch (Exception e)
            {
                return new JObject { ["queue"] = arr, ["warning"] = e.Message };
            }
            o["queue"] = arr;
            o["count"] = arr.Count;
            return o;
        }

        private static JObject BuildClientSummary(PlayerStore ps)
        {
            var o = new JObject { ["present"] = true };
            var instance = ps.currentClientInstance;
            if (instance == null) return o;

            StoreClient client = instance.GetClientBlueprint();
            if (client != null)
            {
                o["name"] = client.displayName;
                o["id"] = client.identifier;
                o["faction"] = client.clientFaction;
                o["intent"] = client.clientIntent.ToString();
                o["isBuying"] = Safe(() => client.IsClientBuying());
                o["isSelling"] = Safe(() => client.IsClientSelling());
                o["cash"] = client.clientCash;
                o["budget"] = Safe(() => client.GetBudget());
                o["dismissable"] = client.dismissable;
                o["isWanted"] = Safe(() => client.IsWanted());
                o["isBargainAvailable"] = client.isBargainAvailable;
                o["isBusinessComplete"] = client.isBusinessComplete;
                o["sellPriceModifier"] = JToken.FromObject(client.sellPriceModifier);
                AddBuyingDemand(o, client);
            }

            // Customer's goods for sale live on frontInvinvElement (display
            // zone). backInvinvElement is the NEGOTIATION zone: it only holds
            // an item after select_item moves one there, so reading it here
            // made every seller look empty-handed.
            var items = new JArray();
            try
            {
                var emp = EmporiumEntry.Instance;
                if (emp != null && emp.frontInvinvElement != null)
                    foreach (var item in emp.frontInvinvElement.childItems)
                        if (item != null) items.Add(ItemToJson(item));
            }
            catch { }
            if (items.Count == 0)
            {
                try
                {
                    var grid = clientGridInvField?.GetValue(instance) as GameGridInventory;
                    if (grid != null)
                        foreach (var item in grid.childItems)
                            if (item != null) items.Add(ItemToJson(item));
                }
                catch { }
            }
            o["items"] = items;

            // negotiation zone contents (items moved there by select_item)
            var playerCounter = new JArray();
            try
            {
                var emp = EmporiumEntry.Instance;
                if (emp != null && emp.backInvinvElement != null)
                    foreach (var item in emp.backInvinvElement.childItems)
                        if (item != null) playerCounter.Add(ItemToJson(item));
            }
            catch { }
            o["playerCounterItems"] = playerCounter;

            // currently selected / negotiated item, if any
            try
            {
                if (ps.currentNegociatedItem != null)
                {
                    o["negotiatedItem"] = ItemToJson(ps.currentNegociatedItem);
                    if (client != null && client.IsClientBuying())
                        o["canSellNegotiatedItem"] = Safe(() => ps.CanSellItemFromTable());
                    if (client != null && client.IsClientSelling())
                        o["canBuyNegotiatedItem"] = Safe(() => ps.CanBuyItemFromTable());
                }
            }
            catch { }
            return o;
        }

        private static void AddBuyingDemand(JObject o, StoreClient client)
        {
            o["buyPriceModifier"] = client.buyPriceModifier;
            o["requiresVariety"] = client.isRequireVariety;
            o["buyingIdList"] = new JArray(client.clientBuyingIdList?.Where(id => !string.IsNullOrEmpty(id))
                ?? Enumerable.Empty<string>());
            o["buyingTagList"] = new JArray(client.clientBuyingTagList?.Where(tag => !string.IsNullOrEmpty(tag))
                ?? Enumerable.Empty<string>());
        }

        private static JObject ItemToJson(GameItem item)
        {
            var o = new JObject
            {
                ["uid"] = item.GetUniqueID(),
                ["id"] = item.identifier,
                ["name"] = item.GetDisplayName(false),
                ["units"] = item.unitCount,
                ["baseValue"] = item.GetBaseValue(),
                ["negotiatedValue"] = item.GetNegociatedValue(),
                ["refreshedValue"] = Safe(() => item.GetRefreshedValue()),
                ["conditionValue"] = Safe(() => item.GetCurrentValue(false, true, false, false, 0)),
                ["retailValue"] = Safe(() => item.GetCurrentValue(true, true, true, true, 0)),
                ["owned"] = PlayerStore.IsInstanceExist() &&
                            PlayerStore.Instance.IsPlayerOwnThisItem(item.identifier)
            };
            // expose active tags so buyers' buyingTagList can be matched
            var tags = new JArray();
            try
            {
                var dict = item.state?.dict;
                if (dict != null)
                    foreach (var kv in dict)
                        if (item.IsTag(kv.Key)) tags.Add(kv.Key);
            }
            catch { }
            o["tags"] = tags;
            if (item.IsTag("LIQUID_CONTAINER_TAG"))
            {
                o["liquidVolumeMl"] = Safe(() => WaterHelper.GetTotalVolume(item) / 1000);
                o["waterPurity"] = Safe(() => WaterHelper.GetWaterPurity(item));
            }
            if (item.identifier == "portable_water_purifier")
                o["remainingDurability"] = Safe(() => DurabilityHelper.GetRealDurability(item));
            if (item.IsTag(AquacultureHelper.FISH_ITEM_TAG))
                o["liveFish"] = Safe(() => AquacultureHelper.IsLiveStock(item));
            if (IndustrialFishFeedHelper.IsFeed(item))
                o["feedKcal"] = Safe(() => IndustrialFishFeedHelper.GetKcal(item));
            // item types (HOUSEHOLD_GOOD etc.) so market-event price effects
            // (NegociationData.itemType) can be matched against inventory
            o["itemTypes"] = Safe(() => item.itemTypes);
            return o;
        }

        // ---------- actions ----------

        private static (int, string) DoAction(string body)
        {
            try { return DoActionChecked(body); }
            catch (Exception e) when (e is InvalidCastException || e is FormatException || e is OverflowException)
            {
                return (400, Err("invalid parameters: " + e.Message));
            }
        }

        private static (int, string) DoActionChecked(string body)
        {
            JObject cmd;
            try { cmd = JObject.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body); }
            catch { return (400, Err("invalid json body")); }

            string action = cmd.Value<string>("action") ?? "";
            // The menu scene owns a dummy PlayerStore (attractiveness 250,
            // cash 0): a REAL run exists only when PlayerStore exists AND the
            // main menu controller is gone.
            bool hasRealRun = PlayerStore.IsInstanceExist()
                              && MainMenuUIController.Instance == null;
            // new_game/continue_run are the actions that must work WITHOUT a
            // run (main menu)
            if (!hasRealRun && action != "new_game" && action != "continue_run")
                return (409, Err("no run loaded"));
            // NB: PlayerStore.Instance lazily CREATES a store (and NREs in the
            // main menu) -- never touch it for the menu actions.
            var ps = (action == "new_game" || action == "continue_run") ? null : PlayerStore.Instance;

            string result;
            switch (action)
            {
                case "new_game": {
                    // Zero-screen run bootstrap. Mirrors the menu flow but
                    // skips the perks/difficulty windows entirely:
                    //   NewGameData.HardReset -> set fields -> CloseNewGameMenu
                    //   + StartNewGameClick (blackscreen -> LoadScene).
                    if (hasRealRun)
                        return (409, Err("already in a run; return to main menu first"));
                    var menu = MainMenuUIController.Instance;
                    if (menu == null) return (409, Err("main menu not available"));

                    string diffId = cmd.Value<string>("difficulty") ?? Difficulty.NORMAL;
                    var diff = Difficulty.Get(diffId);
                    if (diff == null)
                        return (400, Err("unknown difficulty: " + diffId + " (see api/newgame)"));

                    var perkIds = (cmd["traits"] as JArray)?.Select(t => t.ToString()).ToList()
                                  ?? new List<string>();
                    var perks = new List<StartingPerk>();
                    // GetPerkById touches PlayerStore.Instance (NRE in menu);
                    // the directory list is menu-safe (proven by api/newgame).
                    var catalog = StartingPerkList.AllPerkDefinitionsWithMods();
                    foreach (var pid in perkIds)
                    {
                        var p = catalog.FirstOrDefault(x => x.id == pid);
                        if (p == null) return (400, Err("unknown perk: " + pid));
                        perks.Add(p);
                    }
                    // mirror NewGamePerksUI.CanStart: points <= 3, count <= 4+maxSlot
                    int used = perks.Sum(p => p.cost);
                    int maxCount = 4 + perks.Sum(p => p.maxSlot);
                    if (used > 3)
                        return (400, Err("perk point budget exceeded: " + used + " > 3"));
                    if (perks.Count > maxCount)
                        return (400, Err("too many perks: " + perks.Count + " > " + maxCount));
                    foreach (var p in perks)
                    {
                        if (p.incompatiblePerks == null) continue;
                        var clash = perks.FirstOrDefault(q => p.incompatiblePerks.Contains(q.id));
                        if (clash != null)
                            return (400, Err("incompatible perks: " + p.id + " vs " + clash.id));
                    }

                    string scenarioId = cmd.Value<string>("scenarioId") ?? "apprentice";
                    var scenario = StartingScenario.Get(scenarioId);
                    if (scenario == null || !scenario.CanStart())
                        return (400, Err("unavailable starting scenario: " + scenarioId));

                    NewGameData.HardReset();
                    var ngd = NewGameData.Instance;
                    ngd.startType = scenario.startType;
                    ngd.startScenarioId = scenario.id;
                    ngd.difficultyId = diff.id;
                    ngd.hardMode = diff.IsAtLeast(Difficulty.HARD);
                    ngd.skipIntro = scenario.skipIntro || (cmd.Value<bool?>("skipIntro") ?? false);
                    ngd.endlessMode = cmd.Value<bool?>("endless") ?? false;
                    ngd.startingPerks.Clear();
                    foreach (var p in perks) ngd.startingPerks.Add(p);

                    // StartNewGameClick forces skipIntro=true while the lock
                    // object is active. When the caller explicitly asks for the
                    // intro (story clients!), hide the lock first.
                    if (!ngd.skipIntro && menu.skipIntroLock != null)
                        menu.skipIntroLock.SetActive(false);

                    menu.CloseNewGameMenu();
                    menu.StartNewGameClick();
                    result = "new game starting: scenario=" + scenario.id + " difficulty=" + diff.id
                             + " perks=[" + string.Join(",", perkIds) + "]"
                             + " skipIntro=" + ngd.skipIntro + " endless=" + ngd.endlessMode;
                    break;
                }

                case "clear_counter": {
                    // Tidy the counter (mentor's advice): move every
                    // player-owned item on the front/negotiation counters
                    // back into the player inventory so clients have room
                    // to place their goods.
                    var emp = EmporiumEntry.Instance;
                    if (emp == null) return (409, Err("no emporium scene"));
                    int movedTotal = 0;
                    foreach (var grid in new GameInventory[] {
                        emp.frontInvinvElement, emp.backInvinvElement })
                    {
                        if (grid == null) continue;
                        List<GameItem> list = null;
                        try { list = grid.childItems; } catch { }
                        if (list == null) continue;
                        foreach (var item in list.ToArray())
                        {
                            if (item == null) continue;
                            if (!ps.IsPlayerOwnThisItem(item.identifier)) continue;
                            var slot = emp.invElement.TryFindOneValidInventorySlot(item);
                            if (slot == null || slot.numTransfer <= 0) continue;
                            int moved = slot.TryAcceptOnce(item.unitCount);
                            if (moved > 0) movedTotal += moved;
                        }
                    }
                    result = "counter cleared: " + movedTotal + " units";
                    break;
                }

                case "open_shutter":
                    // Go through StoreShutterButton.OpenShutter — the real UI path.
                    // It runs PlayerStore.OnShutterOpened (generates the client queue),
                    // sets storeState=OPEN, plays the shutter animation and audio.
                    // Calling PlayerStore.OpenShutter() alone skips queue generation.
                    if (ps.storeState != PlayerStore.StoreState.MORNING)
                        return (409, Err("store is not in MORNING state (current: " + ps.storeState + ")"));
                    if (!ps.CanStartDay()) return (409, Err("cannot start day now"));
                    if (StoreShutterButton.Instance == null)
                        return (409, Err("shutter button not available"));
                    StoreShutterButton.Instance.OpenShutter();
                    result = "shutter opened";
                    break;

                case "close_shutter": {
                    // Mirror of StoreShutterButton.OnClick for the OPEN state.
                    if (ps.storeState != PlayerStore.StoreState.OPEN)
                        return (409, Err("store is not OPEN (current: " + ps.storeState + ")"));
                    bool force = cmd.Value<bool?>("force") ?? false;
                    if (!ps.CanEndDay() && !force) return (409, Err("cannot end day now"));
                    if (StoreShutterButton.Instance == null)
                        return (409, Err("shutter button not available"));
                    StoreShutterButton.Instance.CloseShutter();
                    result = "shutter close requested";
                    break;
                }

                case "select_item": {
                    // Move an item into the negotiation zone. The zone IS
                    // EmporiumEntry.backInvinvElement: EmporiumEntry.Start hooks
                    // its onSlotAddItemEndFunc to PlayerStore.AddedItemToWeightedArea,
                    // which sets currentNegociatedItem (verified by IL xref).
                    string id = cmd.Value<string>("id");
                    int? uid = cmd.Value<int?>("uid");
                    int? index = cmd.Value<int?>("index");
                    if (string.IsNullOrWhiteSpace(id) && !index.HasValue && !uid.HasValue)
                        return (400, Err("select_item requires a non-empty id, uid or index"));
                    if (uid.HasValue && uid.Value < 0)
                        return (400, Err("uid must be non-negative"));
                    if (index.HasValue && index.Value < 0)
                        return (400, Err("index must be non-negative"));
                    if (!ps.IsClientPresent()) return (409, Err("no client present"));
                    var emp = EmporiumEntry.Instance;
                    if (emp == null) return (409, Err("no emporium scene"));
                    var zone = emp.backInvinvElement;
                    if (zone == null) return (409, Err("no negotiation zone"));
                    GameItem found = null;
                    foreach (var grid in NegotiationSources(emp))
                    {
                        if (grid == null) continue;
                        List<GameItem> list = null;
                        try { list = grid.childItems; } catch { }
                        if (list == null) continue;
                        GameItem cand = null;
                        if (uid.HasValue) cand = list.FirstOrDefault(i => i != null && i.GetUniqueID() == uid.Value);
                        else if (id != null) cand = list.FirstOrDefault(i => i != null && i.identifier == id);
                        else if (index.HasValue) cand = (index.Value >= 0 && index.Value < list.Count) ? list[index.Value] : null;
                        if (cand != null) { found = cand; break; }
                    }
                    if (found == null) return (404, Err("item not found on counters/inventory"));
                    // Canonical placement path (same as GraphUtils.TryAcceptAll):
                    // find a valid slot in the zone, then let the slot accept it.
                    var slot = zone.TryFindOneValidInventorySlot(found);
                    if (slot == null || slot.numTransfer <= 0)
                        return (409, Err("no valid slot in negotiation zone"));
                    int moved = slot.TryAcceptOnce(found.unitCount);
                    if (moved <= 0)
                        return (409, Err("slot refused the item"));
                    result = "item selected: " + found.identifier + " x" + moved;
                    break;
                }

                case "display_item": {
                    int? uid = cmd.Value<int?>("uid");
                    if (!uid.HasValue || uid < 0) return (400, Err("display_item requires a non-negative uid"));
                    if (ps.storeState != PlayerStore.StoreState.MORNING)
                        return (409, Err("merchandise must be displayed before opening"));
                    var emp = EmporiumEntry.Instance;
                    if (emp?.invElement == null || emp.showcaseElement == null)
                        return (409, Err("inventory or showcase is unavailable"));
                    var item = emp.invElement.childItems.FirstOrDefault(i => i != null && i.GetUniqueID() == uid.Value);
                    if (item == null) return (404, Err("item not found in the player inventory"));
                    var slot = emp.showcaseElement.TryFindOneValidInventorySlot(item);
                    if (slot == null || slot.numTransfer <= 0 || slot.TryAcceptOnce(item.unitCount) <= 0)
                        return (409, Err("showcase cannot accept this item"));
                    result = "displayed: " + item.identifier;
                    break;
                }

                case "move_owned_item": {
                    int uid = cmd.Value<int?>("uid") ?? -1;
                    if (uid < 0) return (400, Err("move_owned_item requires uid"));
                    if (ps.IsClientPresent())
                        return (409, Err("finish serving the current customer first"));
                    var emp = EmporiumEntry.Instance;
                    if (emp == null) return (409, Err("no emporium scene"));
                    var item = FindOwnedItem(emp, uid);
                    if (item == null) return (404, Err("owned item not found"));
                    var destination = cmd.Value<string>("destination");
                    GameInventory grid;
                    if (destination == "inventory")
                    {
                        grid = emp.invElement;
                    }
                    else
                    {
                        int machineUid = cmd.Value<int?>("machineUid") ?? -1;
                        if (machineUid < 0 || machineUid == uid) return (400, Err("a different machineUid is required"));
                        var machine = FindOwnedItem(emp, machineUid);
                        if (machine?.identifier != "ras") return (404, Err("owned compatible machine not found"));
                        switch (destination)
                        {
                            case "tank": grid = MachineRAS.GetTankGrid(machine); break;
                            case "water": grid = MachineRAS.GetWaterSlot(machine); break;
                            case "dispenser": grid = MachineRAS.GetDispenserSlot(machine); break;
                            case "butcher": grid = MachineRAS.GetButcherSlot(machine); break;
                            default: return (400, Err("unknown equipment destination"));
                        }
                    }
                    if (grid == null || item.parentInventory == grid)
                        return (409, Err("unavailable destination or item is already there"));
                    var slot = grid.TryFindOneValidInventorySlot(item);
                    if (slot == null || slot.numTransfer <= 0 || slot.TryAcceptOnce(item.unitCount) <= 0)
                        return (409, Err("destination refused this item"));
                    result = "moved " + item.identifier + " to " + destination;
                    break;
                }

                case "use_owned_item_on": {
                    int uid = cmd.Value<int?>("uid") ?? -1;
                    int targetUid = cmd.Value<int?>("targetUid") ?? -1;
                    if (uid < 0 || targetUid < 0 || uid == targetUid)
                        return (400, Err("two different item UIDs are required"));
                    var emp = EmporiumEntry.Instance;
                    if (emp == null) return (409, Err("no emporium scene"));
                    var item = FindOwnedItem(emp, uid);
                    var target = FindOwnedItem(emp, targetUid);
                    if (item == null || target == null) return (404, Err("owned item not found"));
                    if (ps.IsClientPresent() && (!item.IsTag(LabelerHelper.LABELER_TAG)
                        || !ReferenceEquals(target.parentInventory, emp.invElement)))
                        return (409, Err("during a visit, label only an owned item in the player's inventory"));
                    if (!item.CanTarget(target)) return (409, Err("the game does not allow this item use"));
                    item.Target(target);
                    result = "used " + item.identifier + " on " + target.identifier;
                    break;
                }

                case "set_item_label":
                case "close_label_editor": {
                    var editor = LabelerUIManager.Instance;
                    var item = GetLabelEditorItem(editor);
                    int uid = cmd.Value<int?>("uid") ?? -1;
                    if (uid < 0) return (400, Err("expected the editor item uid"));
                    if (item == null || item.GetUniqueID() != uid)
                        return (409, Err("the specified owned item is not in the label editor"));
                    if (action == "close_label_editor")
                    {
                        editor.CloseUI();
                        result = "closed label editor";
                        break;
                    }
                    if (ps.IsClientPresent() && !ReferenceEquals(item.parentInventory, EmporiumEntry.Instance.invElement))
                        return (409, Err("return the item to the player's inventory before changing its label"));
                    string category = cmd.Value<string>("category");
                    string label = cmd.Value<string>("label");
                    if (string.IsNullOrEmpty(category) || string.IsNullOrEmpty(label))
                        return (400, Err("category and label are required"));
                    var element = editor.verticalLayoutGroup.GetComponentsInChildren<LabelerElement>()
                        .FirstOrDefault(field => field.GetCategory() == category);
                    if (element == null || !ItemConditionList.conditionLookup.TryGetValue(category, out var choices))
                        return (400, Err("label category is not editable on this item"));
                    int index = choices.FindIndex(choice => choice.identifier == label);
                    if (index < 0 || index >= element.dropdown.options.Count)
                        return (400, Err("label is not offered for this category"));
                    if (element.dropdown.value != index)
                    {
                        element.dropdown.SetValueWithoutNotify(index);
                        element.OnDropdownValueChanged();
                    }
                    result = "selected label " + label;
                    break;
                }

                case "unselect_item": {
                    // Move the negotiated item out of the negotiation zone,
                    // back to the client-side counter display.
                    if (!ps.IsClientPresent()) return (409, Err("no client present"));
                    var emp = EmporiumEntry.Instance;
                    if (emp == null) return (409, Err("no emporium scene"));
                    var zone = emp.backInvinvElement;
                    if (zone == null) return (409, Err("no negotiation zone"));
                    List<GameItem> list = null;
                    try { list = zone.childItems; } catch { }
                    GameItem cur = (list != null) ? list.FirstOrDefault(i => i != null) : null;
                    if (cur == null) return (409, Err("negotiation zone empty"));
                    var target = (GameInventory)emp.frontInvinvElement ?? emp.invElement;
                    var slot = target.TryFindOneValidInventorySlot(cur);
                    if (slot == null || slot.numTransfer <= 0)
                        return (409, Err("no valid slot to move back"));
                    int moved = slot.TryAcceptOnce(cur.unitCount);
                    if (moved <= 0)
                        return (409, Err("slot refused the item"));
                    result = "item unselected: " + cur.identifier + " x" + moved;
                    break;
                }

                case "bargain": {
                    string type = (cmd.Value<string>("type") ?? "").ToLowerInvariant();
                    int percent = cmd.Value<int?>("percent") ?? 10;
                    var validTypes = new[] { "discount", "markup", "buying_markup", "buying_discount", "blackmail", "threaten" };
                    if (!validTypes.Contains(type)) return (400, Err("unknown bargain type: " + type));
                    if (percent <= 0 || percent > 100) return (400, Err("percent must be between 1 and 100"));
                    var bm = BargainUIManager.Instance;
                    if (bm == null) return (409, Err("bargain manager not available"));
                    switch (type)
                    {
                        case "discount":
                            if (!bm.CanOfferDiscount()) return (409, Err("cannot offer discount now"));
                            bm.OfferDiscount(percent); break;
                        case "markup":
                            if (!bm.CanOfferMarkup()) return (409, Err("cannot offer markup now"));
                            bm.OfferMarkup(percent); break;
                        case "buying_markup":
                            if (!bm.CanOfferBuyingMarkup()) return (409, Err("cannot offer buying markup now"));
                            bm.OfferBuyingMarkup(percent); break;
                        case "buying_discount":
                            if (!bm.CanDemandBuyingDiscount()) return (409, Err("cannot demand buying discount now"));
                            bm.DemandBuyingDiscount(percent); break;
                        case "blackmail":
                            if (!bm.CanBlackmail()) return (409, Err("cannot blackmail now"));
                            bm.Blackmail(); break;
                        case "threaten":
                            if (!bm.CanThreatenAug()) return (409, Err("cannot threaten now"));
                            bm.ThreatenAug(); break;
                    }
                    result = "bargain offered: " + type + (type.StartsWith("buying") || type == "discount" || type == "markup" ? " " + percent + "%" : "");
                    break;
                }

                case "dialogue_advance": {
                    // Same as pressing SPACE in a conversation.
                    var dm = DialogUIManager.Instance;
                    if (dm == null || dm.currentDialog == null)
                        return (409, Err("no active dialogue"));
                    // A pending choice reports IsCurrentDialogEnd()==true;
                    // check choice BEFORE the end flag.
                    if (dm.IsChoice()) return (409, Err("dialogue requires a choice"));
                    if (dm.IsCurrentDialogEnd()) return (409, Err("no active dialogue"));
                    dm.OnAdvancePressed();
                    result = "dialogue advanced";
                    break;
                }

                case "dialogue_choice": {
                    int? idxValue = cmd.Value<int?>("index");
                    if (!idxValue.HasValue || idxValue.Value < 0)
                        return (400, Err("dialogue_choice requires a non-negative index"));
                    int idx = idxValue.Value;
                    var dm = DialogUIManager.Instance;
                    if (dm == null || dm.currentDialog == null)
                        return (409, Err("no active dialogue"));
                    // NB: choice dialogs report IsCurrentDialogEnd()==true while
                    // waiting (landlord rent etc.) — do NOT gate on isEnd here.
                    if (!dm.IsChoice()) return (409, Err("current dialogue has no choice"));
                    var choices = dm.currentDialog.choices as System.Collections.ICollection;
                    if (choices != null && idx >= choices.Count)
                        return (400, Err("dialogue choice index out of range: " + idx));
                    dm.SelectChoice(idx);
                    result = "choice selected: " + idx;
                    break;
                }

                case "call_next":
                    if (!ps.CanNextClient()) return (409, Err("cannot call next client now"));
                    ps.TryCallNextClient();
                    result = "next client called";
                    break;

                case "dismiss_client":
                    if (!ps.IsClientPresent()) return (409, Err("no client present"));
                    if (!ps.CanDismissCurrentClient()) return (409, Err("client not dismissable"));
                    ps.TryPlayerDismissCurrentClient(false);
                    result = "client dismissed";
                    break;

                case "end_day":
                    if (ps.storeState != PlayerStore.StoreState.OPEN || !ps.CanEndDay())
                        return (409, Err("cannot end day now; store must be OPEN with an empty queue"));
                    ps.EndDay();
                    result = "day ended";
                    break;

                case "afterhours_dumping_ground": {
                    var map = MapUIManager.Instance;
                    var location = ModHelper.GetAfterhourLocation("dumping_ground");
                    if (map == null || !CanVisitDumpingGround(ps, map, location))
                        return (409, Err("the dumping ground is not currently available"));
                    map.Travel(location);
                    result = "travelling to the dumping ground";
                    break;
                }

                case "afterhours_search": {
                    var map = MapUIManager.Instance;
                    if (map == null || map.IsInTransit || map.Current?.Id != "dumping_ground"
                        || !ScavHelper.CanScavenge())
                        return (409, Err("scavenging is not currently available"));
                    map.ScavengeButtonClick();
                    result = "used one scavenging attempt";
                    break;
                }

                case "afterhours_return": {
                    var map = MapUIManager.Instance;
                    var emp = EmporiumEntry.Instance;
                    if (map == null || map.IsInTransit || map.Current?.Id != "dumping_ground" || emp == null)
                        return (409, Err("there is no dumping ground visit to finish"));
                    var pockets = new GameInventory[] { emp.afterhourPocketSlotInvLeft, emp.afterhourPocketSlotInvRight };
                    int collected = 0;
                    if (emp.afterhourInventory?.childItems != null)
                        foreach (var item in emp.afterhourInventory.childItems.Where(item => item != null)
                            .OrderByDescending(item => item.GetBaseValue()).ToArray())
                            foreach (var pocket in pockets)
                            {
                                var slot = pocket?.TryFindOneValidInventorySlot(item);
                                if (slot == null || slot.numTransfer <= 0) continue;
                                int moved = slot.TryAcceptOnce(item.unitCount);
                                if (moved <= 0) continue;
                                collected += moved;
                                break;
                            }
                    map.ReturnNow();
                    result = "returning from the dumping ground; pocketed units: " + collected;
                    break;
                }

                case "sleep": {
                    if (ps.storeState != PlayerStore.StoreState.CLOSED)
                        return (409, Err("store not CLOSED; call end_day first"));
                    var panel = EndOfDayUIManager.Instance;
                    if (panel == null || panel.UI == null)
                        return (409, Err("end-of-day window is missing; reopening the run from its last save is required"));
                    if (SleepConfirmationPending(panel))
                        return (409, Err("sleep already confirmed for today"));
                    if (!panel.IsOpen)
                    {
                        var bedroll = UnityEngine.Object.FindObjectOfType<StoreBedroll>();
                        if (bedroll == null) return (409, Err("store bedroll is unavailable"));
                        bedroll.OnClick();
                    }
                    if (!panel.IsOpen)
                        return (409, Err("bedroll did not open the end-of-day window"));
                    result = "sleep ui opened";
                    break;
                }

                case "set_nightly_service": {
                    string id = cmd.Value<string>("id");
                    bool? enabled = cmd.Value<bool?>("enabled");
                    if (string.IsNullOrWhiteSpace(id) || !enabled.HasValue)
                        return (400, Err("set_nightly_service requires id and enabled"));
                    var panel = EndOfDayUIManager.Instance;
                    if (ps.storeState != PlayerStore.StoreState.CLOSED || panel == null || !panel.IsOpen)
                        return (409, Err("open the end-of-day window before changing services"));
                    if (SleepConfirmationPending(panel))
                        return (409, Err("sleep already confirmed for today"));
                    var service = ps.storeService?.FirstOrDefault(s => s != null && s.id == id);
                    if (service == null) return (404, Err("nightly service not found"));
                    if (!service.unlocked || service.isMandatory || service.IsOnCooldown())
                        return (409, Err("nightly service is not toggleable"));
                    if (service.isUsing != enabled.Value)
                    {
                        service.isUsing = enabled.Value;
                        TutorialUIManager.Instance?.DisableNightlyServiceTutorial();
                        panel.RefreshUI();
                    }
                    result = id + (enabled.Value ? " enabled" : " disabled");
                    break;
                }

                case "sleep_confirm": {
                    // Confirms the end-of-day screen: saves and advances to the
                    // next day (game autosaves on sleep).
                    if (ps.storeState != PlayerStore.StoreState.CLOSED)
                        return (409, Err("store not CLOSED; call end_day first"));
                    var panel = EndOfDayUIManager.Instance;
                    if (SleepConfirmationPending(panel))
                        return (409, Err("sleep already confirmed for today"));
                    if (panel == null || !panel.IsOpen)
                        return (409, Err("end-of-day UI is not open; call sleep first"));
                    // The game's fade/saving callback runs later. Do not start a
                    // second settlement if a client repeats the request.
                    confirmedSleepPanel = panel;
                    confirmedSleepDay = StoreStation.Instance.dayCounter;
                    panel.OnEndDayButtonClick();
                    result = "sleep confirmed; verify next morning and save status";
                    break;
                }

                case "buy_from_table":
                    if (!ps.IsClientPresent()) return (409, Err("no client present"));
                    if (!ps.CanBuyItemFromTable()) return (409, Err("cannot buy from table now"));
                    ps.BuyItemFromTable();
                    result = "bought from table";
                    break;

                case "buy_all_from_table":
                    if (!ps.IsClientPresent()) return (409, Err("no client present"));
                    if (!ps.CanBuyItemFromTable()) return (409, Err("cannot buy from table now"));
                    ps.BuyAllItemFromTable();
                    result = "bought all from table";
                    break;

                case "sell_from_table": {
                    bool all = cmd.Value<bool?>("all") ?? false;
                    if (!ps.CanSellItemFromTable(all)) return (409, Err("cannot sell from table now"));
                    ps.SellItemFromTable();
                    result = "sold from table";
                    break;
                }

                case "sell_all_from_table":
                    if (!ps.CanSellItemFromTable(true)) return (409, Err("cannot sell all from table now"));
                    ps.SellAllItemFromTable();
                    result = "sold all from table";
                    break;

                case "accept_barter":
                    if (!ps.IsClientPresent()) return (409, Err("no client present"));
                    ps.AcceptBarter();
                    result = "barter accepted";
                    break;

                case "place_sell": {
                    int uid = cmd.Value<int?>("uid") ?? -1;
                    if (uid < 0) return (400, Err("place_sell requires a non-negative uid"));
                    var item = FindItem(uid);
                    if (item == null) return (404, Err("item not found"));
                    ps.PlacedItemForSelling(item);
                    result = "item placed for selling";
                    break;
                }

                case "place_buy": {
                    int uid = cmd.Value<int?>("uid") ?? -1;
                    if (uid < 0) return (400, Err("place_buy requires a non-negative uid"));
                    var item = FindItem(uid);
                    if (item == null) return (404, Err("item not found"));
                    ps.PlacedItemForBuying(item);
                    result = "item placed for buying";
                    break;
                }

                case "to_menu": {
                    // Quit current run back to the main menu (same path as the
                    // escape menu button). Does NOT save; sleep first if the
                    // current day should be kept.
                    var sui = StoreUIManager.Instance;
                    if (sui == null || sui.escapeUIManager == null)
                        return (409, Err("store UI not available"));
                    sui.escapeUIManager.OnMainMenu();
                    result = "leaving to main menu";
                    break;
                }
                case "continue_run": {
                    if (hasRealRun)
                        return (409, Err("already in a run; use to_menu first"));
                    var mm = MainMenuUIController.Instance;
                    if (mm == null) return (409, Err("main menu not available"));
                    int? slot = cmd.Value<int?>("slot");
                    if (slot < 0) return (400, Err("slot must be non-negative"));
                    if (!slot.HasValue)
                        slot = SaveUIManager.GetOrderedSlotIds().Select(id => (int?)id).FirstOrDefault();
                    if (!slot.HasValue) return (409, Err("no resumable save"));
                    var saved = ReadSlotStatus(slot.Value);
                    if (saved.Value<bool?>("intact") != true || saved.Value<bool?>("hasSaveKeys") != true
                        || saved["savedDay"] == null)
                        return (409, Err("save slot " + slot.Value + " cannot be loaded: "
                            + (saved.Value<string>("detail") ?? "save data or preview is missing")));

                    // Use the current LoadGameUI slot path. The old menu
                    // Continue/perks flow does not set the saved slot.
                    var data = NewGameData.Instance;
                    if (data == null) return (409, Err("main menu game data is unavailable"));
                    data.saveSlot = slot.Value;
                    data.saveFile = SaveFiles.Slot(slot.Value);
                    if (LoadGameUI.IsOpen) LoadGameUI.Close();
                    mm.StartNewGameClick();
                    result = "loading save slot " + slot.Value;
                    break;
                }

                default:
                    return (400, Err("unknown action: " + action));

                // Dev-only actions (experiment infrastructure; exclude from
                // Workshop release builds or document as debug-only).
                case "dev_close_ui": {
                    // Close only these transient panels. CloseAllWindows destroys
                    // the scene-long end-of-day window even while it is hidden.
                    var closed = new List<string>();
                    try
                    {
                        var wui = WildUIManager.Instance;
                        if (wui != null) { wui.CloseUI(); closed.Add("wild_ui"); }
                    }
                    catch { }
                    try
                    {
                        var hui = HandnoteUIManager.Instance;
                        if (hui != null) { hui.ClosePanel(); closed.Add("handnote"); }
                    }
                    catch { }
                    result = "closed: " + string.Join(",", closed);
                    break;
                }
                case "dev_timescale": {
                    float scale = cmd.Value<float?>("scale") ?? 1f;
                    if (scale < 0.1f || scale > 10f)
                        return (400, Err("scale out of range [0.1, 10]"));
                    UnityEngine.Time.timeScale = scale;
                    result = "timeScale=" + UnityEngine.Time.timeScale;
                    break;
                }
            }

            var response = new JObject
            {
                ["ok"] = true,
                ["result"] = result,
                ["state"] = BuildState()
            };
            return (200, response.ToString(Newtonsoft.Json.Formatting.None));
        }

        private static GameItem FindItem(int uid)
        {
            if (uid < 0 || !PlayerStore.IsInstanceExist()) return null;
            foreach (var item in GetAllPlayerItems(PlayerStore.Instance))
                if (item.GetUniqueID() == uid) return item;
            return null;
        }

        private static JObject BuildDebugInventory()
        {
            var o = new JObject();
            if (!PlayerStore.IsInstanceExist()) { o["hasRun"] = false; return o; }
            var ps = PlayerStore.Instance;
            try
            {
                var store = ps.GetStoreInventory();
                o["storeInv_directCount"] = store == null ? -1 : store.childItems.Count;
            }
            catch (Exception e) { o["storeInv_error"] = e.Message; }
            try
            {
                var grid = storeGridInvField?.GetValue(ps) as GameGridInventory;
                o["gridInv_null"] = grid == null;
                if (grid != null)
                {
                    o["gridInv_directCount"] = grid.childItems.Count;
                    o["gridInv_childrenStorages"] = grid.children.Count;
                }
            }
            catch (Exception e) { o["gridInv_error"] = e.Message; }
            try
            {
                o["checkTagEmpty_count"] = ps.CheckInventoryWithTag("").Count;
            }
            catch (Exception e) { o["checkTag_error"] = e.Message; }
            int total = 0;
            foreach (var _ in GetAllPlayerItems(ps)) total++;
            o["recursive_total"] = total;
            return o;
        }

        private static JObject BuildDebugGrids()
        {
            var arr = new JArray();
            int ownedCount = 0;
            PlayerStore ps = PlayerStore.IsInstanceExist() ? PlayerStore.Instance : null;
            foreach (var item in ItemTracker.All())
            {
                if (item == null) continue;
                bool owned = false;
                if (ps != null) { try { owned = ps.IsPlayerOwnThisItem(item.identifier); } catch { } }
                if (owned) ownedCount++;
                if (arr.Count < 20)
                {
                    var entry = new JObject { ["id"] = item.identifier, ["owned"] = owned };
                    try { entry["uid"] = item.GetUniqueID(); } catch { }
                    try
                    {
                        var parents = new JArray();
                        foreach (var p in item.parents) parents.Add(p == null ? "null" : p.GetType().Name);
                        entry["parents"] = parents;
                    }
                    catch { }
                    arr.Add(entry);
                }
            }
            return new JObject
            {
                ["tracked"] = ItemTracker.Count,
                ["owned"] = ownedCount,
                ["sample"] = arr
            };
        }

        // ---------- intel: market events / calendar / wanted / commissions ----------

        private static JObject EventToJson(StoreEvent ev, int? startsInDays)
        {
            var o = new JObject
            {
                ["id"] = ev.identifier,
                ["name"] = Safe(() => ev.GetDisplayName()),
                ["newsName"] = ev.newsName,
                ["newsDescription"] = ev.newsDescription,
                ["startDay"] = ev.startDay,
                ["duration"] = ev.duration,
                ["currentDay"] = ev.currentDay,
                ["daysLeft"] = ev.duration - ev.currentDay,
                ["isFactionOperation"] = ev.isFactionOperation,
                ["sourceFaction"] = ev.sourceFaction,
                ["isKnown"] = ev.IsKnown,
                ["isShortage"] = Safe(() => ev.IsShortage()),
                ["isSurplus"] = Safe(() => ev.IsSurplus()),
                ["priceEffect"] = Safe(() => ev.GetEventPriceEffect())
            };
            if (startsInDays.HasValue) o["startsInDays"] = startsInDays.Value;
            var effects = new JArray();
            try
            {
                if (ev.negociationDatas != null)
                    foreach (var nd in ev.negociationDatas)
                    {
                        if (nd == null) continue;
                        effects.Add(new JObject
                        {
                            ["itemType"] = nd.itemType,
                            ["value"] = nd.value,
                            ["display"] = nd.publicDisplay,
                            ["reason"] = nd.reason
                        });
                    }
            }
            catch { }
            o["priceEffects"] = effects;
            return o;
        }

        private static StoreEventManager GetEventManager()
        {
            try { return StoreStation.Instance?.storeEventManager; }
            catch { return null; }
        }

        private static JObject BuildEvents()
        {
            var o = new JObject();
            if (!PlayerStore.IsInstanceExist()) { o["inRun"] = false; return o; }
            o["inRun"] = true;
            o["newspaperUnlocked"] = Safe(() => PlayerStore.Instance.isNewspaperUnlocked);
            var active = new JArray();
            try
            {
                var mgr = GetEventManager();
                if (mgr != null)
                    foreach (var ev in mgr.GetActiveEvents())
                        if (ev != null) active.Add(EventToJson(ev, null));
            }
            catch (Exception e) { o["eventsError"] = e.Message; }
            o["active"] = active;
            o["count"] = active.Count;
            return o;
        }

        private static JObject BuildCalendar()
        {
            var o = new JObject();
            if (!PlayerStore.IsInstanceExist()) { o["inRun"] = false; return o; }
            o["inRun"] = true;
            var ps = PlayerStore.Instance;
            o["dayUntilRent"] = ps.dayUntilRent;
            o["rentValue"] = ps.rentValue;
            o["dayUntilLoan"] = ps.dayUntilLoan;
            o["loanValue"] = ps.loanValue;
            var forecast = new JArray();
            try
            {
                var mgr = GetEventManager();
                if (mgr != null && mgr.futurEvents != null)
                    for (int i = 0; i < mgr.futurEvents.Count; i++)
                    {
                        var ev = mgr.futurEvents[i];
                        if (ev == null) continue;
                        int dayOff = (mgr.futurEventsDay != null && i < mgr.futurEventsDay.Count)
                            ? mgr.futurEventsDay[i] : 0;
                        forecast.Add(EventToJson(ev, dayOff));
                    }
            }
            catch (Exception e) { o["forecastError"] = e.Message; }
            o["forecast"] = forecast;
            return o;
        }

        private static JObject BuildWanted()
        {
            var o = new JObject();
            if (!PlayerStore.IsInstanceExist()) { o["inRun"] = false; return o; }
            o["inRun"] = true;
            var ps = PlayerStore.Instance;
            var posters = new JArray();
            try
            {
                var status = ps.wantedStatus; // Dictionary<string,int>
                foreach (var id in StoreClientListWanted.POSTER_IDS)
                {
                    int st;
                    posters.Add(new JObject
                    {
                        ["id"] = id,
                        ["status"] = (status != null && status.TryGetValue(id, out st)) ? st : 0
                    });
                }
                o["visitedToday"] = Safe(() => ps.wantedPersonVisitedToday);
                o["lastVisitor"] = ps.wantedPersonVisitedName;
            }
            catch (Exception e) { o["wantedError"] = e.Message; }
            o["posters"] = posters;
            return o;
        }

        private static JObject BuildCommissions()
        {
            var o = new JObject();
            if (!PlayerStore.IsInstanceExist()) { o["inRun"] = false; return o; }
            o["inRun"] = true;
            var arr = new JArray();
            try
            {
                var ps = PlayerStore.Instance;
                if (ps.storeRequests != null)
                    foreach (var r in ps.storeRequests)
                    {
                        if (r == null) continue;
                        arr.Add(new JObject
                        {
                            ["id"] = r.id,
                            ["title"] = r.title,
                            ["description"] = r.description,
                            ["factionId"] = r.factionId,
                            ["faction"] = Safe(() => r.GetFactionDisplayName()),
                            ["requester"] = r.requesterName,
                            ["daysLeft"] = r.duration,
                            ["requestedItem"] = r.requestedItem,
                            ["requiredItem"] = r.requiredItem,
                            ["requiredItemCount"] = r.requiredItemCount,
                            ["creditReward"] = r.creditReward,
                            ["reputationReward"] = r.reputationReward,
                            ["sourceEventId"] = r.sourceEventId,
                            ["canFill"] = Safe(() => r.CanFillRequest())
                        });
                    }
            }
            catch (Exception e) { o["commissionsError"] = e.Message; }
            o["commissions"] = arr;
            o["count"] = arr.Count;
            return o;
        }

        // ---------- helpers ----------

        private static (int, string) Ok(JObject o) =>
            (200, o.ToString(Newtonsoft.Json.Formatting.None));

        private static string Err(string msg) =>
            "{\"error\":\"" + BridgeServer.Escape(msg) + "\"}";

        private static JToken Safe<T>(Func<T> f)
        {
            try { return JToken.FromObject(f()); }
            catch { return JValue.CreateNull(); }
        }
    }
}
