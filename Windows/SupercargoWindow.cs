using System.Collections.Generic;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public class SupercargoWindow : KitWindow
    {
        private const float ButtonHeight = 28f;

        public override string WindowKey => "SupercargoWindow";
        protected override string Title => "Supercargo";
        // The IMGUI window sized itself to ButtonHeight * 14 + 32 of content plus 40; two more rows for the dockhands,
        // one for layering, one for trading opportunities, two for selling by the plan.
        protected override Rect DefaultRect => new Rect(880, 340, 300, ButtonHeight * 20 + 32f + 40f);

        private float _nextSnapshotRefreshTime;
        private int _keptCargoCount;
        private bool _canBulkSellUnmarkedCargo;
        private int _planCargoHere;
        private List<string> _planPorts = new List<string>();
        private string _bulkSellBlockReason;
        private bool _isCurrentBoatMoored;
        private bool _isCurrentBoatAnchored;
        private PortDude _tradeDude;
        private int _loadableDockCargoCount;
        private CargoArea _statsArea;
        private int _statsVersion = -1;
        private float _areaVolume;
        // The Clear button asks again before throwing away the painted area.
        private float _confirmClearUntil;
        private const float ConfirmClearSeconds = 3f;

        private KitLabel _mooring, _trader, _kept, _bulkSellReason, _tradeNote;
        private KitButton _tradeBook, _missionList, _sellAll, _loadAll, _opportunities, _buyPlan, _sellPlan, _forgetNote;
        private KitLabel _areaNone, _areaStats, _paintHint, _paintProblem;
        private KitPanel _areaPanel;
        private KitButton _paint, _erase, _stop, _clear;
        private KitSlider _brush, _stack;
        private KitToggle _overlay, _keepStamps, _hireDockhands, _layerHolds, _standFirstLayer, _buyUnasked, _sellUnasked;
        private KitLabel _dockhands;

        private readonly KitButton[] _zoneRows = new KitButton[8];
        private List<CargoArea.Zone> _zones = new List<CargoArea.Zone>();
        private CargoArea _zonesArea;
        private int _zonesVersion = -1;
        private float _nextZoneTime;
        private KitPanel _zonePanel, _zoneDetail;
        private KitLabel _zoneTitle, _zoneMore;
        private KitField _zoneName;
        private KitButton _zoneEarlier, _zoneLater, _zoneDefault, _heavyFrom;
        private KitToggle _zoneHeavy, _zoneWater, _zoneLoose;

        private static Core.SupercargoSettings Settings => VirtualCrewManager.Instance.Settings.Supercargo;

        protected override void Build(KitPanel body)
        {
            body.Label("Cargo Orders");
            _mooring = body.Label("");

            // Opens the nearby port trader's trade book or mission list without walking to the trader.
            _trader = body.Label("");
            var traderRow = body.Row();
            _tradeBook = traderRow.Button("Trade Book", () => { if (_tradeDude) _tradeDude.ActivateMissionListUI(openEconomyUI: true); });
            _missionList = traderRow.Button("Mission List", () => { if (_tradeDude) _tradeDude.ActivateMissionListUI(openEconomyUI: false); });

            // What to buy where, worked out with the supercargo (docs/TradingOpportunities.md), and the plan noted down.
            _opportunities = body.Button("Trading Opportunities", () =>
            {
                // Closes the inventory if the mouse was freed with it; the mouse stays free after the conversation.
                FreeMouseMode.OpenConversation(SupercargoTradeDialog.AskAnyone);
            });
            _tradeNote = body.Label("");
            _buyPlan = body.Button("Buy by the Plan", () => SupercargoTradeDialog.BuyByPlan());
            _sellPlan = body.Button("Sell the Plan", () =>
            {
                SupercargoTradeService.OrderSellPlan();
                _nextSnapshotRefreshTime = 0f;
            });
            _forgetNote = body.Button("Strike Out the Plan", () => Settings.NoteTrade(null));
            _buyUnasked = body.Toggle("Buy by the plan without asking", Settings.TradeAutomatic, v => Settings.TradeAutomatic = v);
            _sellUnasked = body.Toggle("Sell by the plan without asking", Settings.SellAutomatic, v => Settings.SellAutomatic = v);

            _kept = body.Label("");
            _keepStamps = body.Toggle("Show KEEP marks on cargo", SupercargoTradeService.ShowKeepStamps, v =>
            {
                // The toggle assigns every repaint; only write (and save) the config on a real change.
                if (Plugin.ShowKeepStamps != null && Plugin.ShowKeepStamps.Value != v)
                    Plugin.ShowKeepStamps.Value = v;
            });

            _sellAll = body.Button("Sell All Unmarked Cargo", () =>
            {
                // The supercargo acknowledges the sale (bark.cargo.sell_order) or says there's nothing to sell.
                SupercargoTradeService.OrderSellAllUnmarked();
                _nextSnapshotRefreshTime = 0f;
            });
            _bulkSellReason = body.Label("");

            _loadAll = body.Button("Load All Dock Cargo", () =>
            {
                CargoLoadService.OrderLoadAll();
                _nextSnapshotRefreshTime = 0f;
            });

            // With every deckhand busy, townsfolk hauling crates nearby are paid to load and unload as well.
            _hireDockhands = body.Toggle("Hire dockhands", Settings.HireDockhands, v => Settings.HireDockhands = v);
            _dockhands = body.Label("");

            BuildCargoAreaControls(body);
        }

        // Painting the cargo area: walk through the space to be used for cargo while painting (erasing takes it out).
        private void BuildCargoAreaControls(KitPanel body)
        {
            body.Space(8);
            _areaNone = body.Label("Cargo area: no boat");
            _areaPanel = body.Column();
            _areaStats = _areaPanel.Label("");

            var modeRow = _areaPanel.Row();
            _paint = modeRow.Button("Paint", () => CargoAreaPainter.SetMode(CargoPaintMode.Paint));
            _erase = modeRow.Button("Erase", () => CargoAreaPainter.SetMode(CargoPaintMode.Erase));
            _stop = modeRow.Button("Stop", () => CargoAreaPainter.SetMode(CargoPaintMode.Off));

            _paintHint = _areaPanel.Label("");
            _paintProblem = _areaPanel.Label("");

            _brush = _areaPanel.Slider("", 0.3f, 3f, CargoAreaPainter.BrushRadius,
                v => CargoAreaPainter.BrushRadius = v,
                v => "Brush " + v.ToString("0.0") + "m");
            // Cargo open to the sky is always stowed in layers; this does it under a deck too, while there's crouching
            // room above the cargo (CargoStowLayers).
            _layerHolds = _areaPanel.Toggle("Layer cargo in closed holds", Settings.LayerEnclosedHolds, v => Settings.LayerEnclosedHolds = v);
            // Crates on the floor stand as tall as they fit, to keep them clear of bilge water (CargoFirstLayer).
            _standFirstLayer = _areaPanel.Toggle("Stand first layer on end", Settings.StandFirstLayer, v => Settings.StandFirstLayer = v);
            _stack = _areaPanel.Slider("", CargoArea.MinStackHeight, CargoArea.MaxStackHeight, CargoArea.MinStackHeight,
                v =>
                {
                    var area = CargoAreaPainter.GetActiveArea();
                    if (area != null)
                        area.StackHeight = v;
                },
                v => "Stack " + v.ToString("0.0") + "m");

            BuildZoneControls();

            var lastRow = _areaPanel.Row();
            _overlay = lastRow.Toggle("Show cargo area", CargoAreaPainter.ShowOverlay, v => CargoAreaPainter.ShowOverlay = v);
            _clear = lastRow.Button("Clear Area", () =>
            {
                bool confirming = Time.realtimeSinceStartup < _confirmClearUntil;
                if (confirming)
                {
                    CargoAreaPainter.ClearActiveArea();
                    _confirmClearUntil = 0f;
                }
                else
                {
                    _confirmClearUntil = Time.realtimeSinceStartup + ConfirmClearSeconds;
                }
            });
        }

        // The separate parts of the area, in the order they fill: pick one to name it, move it, or keep kinds of cargo out.
        private void BuildZoneControls()
        {
            _zonePanel = _areaPanel.Column();
            _zoneTitle = _zonePanel.Label("");
            for (int i = 0; i < _zoneRows.Length; i++)
            {
                int row = i;
                _zoneRows[i] = _zonePanel.Button("", () => PickZone(row < _zones.Count ? _zones[row] : null));
            }
            _zoneMore = _zonePanel.Label("");

            _zoneDetail = _zonePanel.Column();
            _zoneName = _zoneDetail.Field("", v =>
            {
                if (_zoneName != null && _zoneName.IsFocused)
                    CargoAreaPainter.GetActiveArea()?.RenameZone(PickedZone(), v);
            }, "Name this area");
            _zoneName.Input.characterLimit = CargoArea.MaxZoneNameLength;
            var moveRow = _zoneDetail.Row();
            _zoneEarlier = moveRow.Button("Load Earlier", () => CargoAreaPainter.GetActiveArea()?.MoveZone(PickedZone(), -1));
            _zoneLater = moveRow.Button("Load Later", () => CargoAreaPainter.GetActiveArea()?.MoveZone(PickedZone(), 1));
            _zoneHeavy = ZoneToggle("Heavy cargo", Core.CargoKinds.Heavy);
            _zoneWater = ZoneToggle("Water-sensitive cargo", Core.CargoKinds.WaterSensitive);
            _zoneLoose = ZoneToggle("Loose items", Core.CargoKinds.Loose);

            _zoneDefault = _zonePanel.Button("Load Lowest First", () => CargoAreaPainter.GetActiveArea()?.ClearZoneOrder());
            // One line for every part and every ship: what is heavy is the player's say (HeavyCargoWindow).
            _heavyFrom = _zonePanel.Button("Heavy Cargo...", () => GetComponent<HeavyCargoWindow>()?.ToggleWindow());
        }

        private KitToggle ZoneToggle(string label, Core.CargoKinds kind) =>
            _zoneDetail.Toggle(label, true, v => CargoAreaPainter.GetActiveArea()?.SetZoneTakes(PickedZone(), kind, v));

        private void PickZone(CargoArea.Zone zone)
        {
            // A second click lets go of it.
            CargoAreaOverlay.Selected = zone == null || zone == PickedZone() ? (CargoArea.PaintedRun?)null : zone.Anchor;
            var picked = PickedZone();
            _zoneName.Input.text = picked != null && picked.Named ? picked.Name : "";
        }

        private static CargoArea.Zone PickedZone()
        {
            var cell = CargoAreaOverlay.Selected;
            return cell.HasValue ? CargoAreaPainter.GetActiveArea()?.ZoneAt(cell.Value.Ix, cell.Value.Iz, cell.Value.Run.FloorY) : null;
        }

        private void RefreshZones(CargoArea area)
        {
            CargoAreaOverlay.KeepSelected();
            // While the brush is moving the parts change several times a second, and finding them takes a while.
            if (area != _zonesArea || (area.Version != _zonesVersion && (CargoAreaPainter.Mode == CargoPaintMode.Off || Time.realtimeSinceStartup >= _nextZoneTime)))
            {
                _zones = area.Zones;
                _zonesArea = area;
                _zonesVersion = area.Version;
                _nextZoneTime = Time.realtimeSinceStartup + 1f;
            }

            _zonePanel.Visible = _zones.Count > 0;
            if (_zones.Count == 0)
                return;
            if (area.Version != _zonesVersion)
                return;

            var picked = PickedZone();
            _zoneTitle.Set(area.ZonesOrdered ? "Loading order (yours)" : "Loading order (lowest first)");
            for (int i = 0; i < _zoneRows.Length; i++)
            {
                _zoneRows[i].Visible = i < _zones.Count;
                if (i >= _zones.Count)
                    continue;
                var zone = _zones[i];
                _zoneRows[i].Set(zone.Level + 1 + ". " + zone.Name + ", " + zone.SquareMetres.ToString("0.0") + " sq m" + (zone.Barred != Core.CargoKinds.None ? " *" : ""));
                _zoneRows[i].Selected = zone == picked;
            }
            _zoneMore.Visible = _zones.Count > _zoneRows.Length;
            if (_zoneMore.Visible)
                _zoneMore.Set("and " + (_zones.Count - _zoneRows.Length) + " smaller or later");

            _zoneDetail.Visible = picked != null;
            _zoneDefault.Visible = area.ZonesOrdered;
            _heavyFrom.Set("Heavy Cargo: " + HeavyCargoWindow.Caption(Plugin.HeavyStartsAt.Value) + " and Denser");
            if (picked == null)
                return;
            _zoneName.Text = picked.Named ? picked.Name : "";
            int at = _zones.IndexOf(picked);
            _zoneEarlier.Interactable = at > 0;
            _zoneLater.Interactable = at >= 0 && at < _zones.Count - 1;
            _zoneHeavy.Value = (picked.Barred & Core.CargoKinds.Heavy) == 0;
            _zoneWater.Visible = CargoKindOf.WaterMatters;
            _zoneWater.Value = (picked.Barred & Core.CargoKinds.WaterSensitive) == 0;
            _zoneLoose.Value = (picked.Barred & Core.CargoKinds.Loose) == 0;
        }

        protected override void Refresh()
        {
            RefreshSnapshotIfNeeded();

            _mooring.Set(_isCurrentBoatMoored ? "Boat moored"
                : _isCurrentBoatAnchored ? "Boat anchored"
                : "Boat not moored");

            bool haveDude = _tradeDude;
            _trader.Set(haveDude
                ? "Trader: " + _tradeDude.GetPort().GetPortName()
                : "Trader: none within reach");
            bool gameUiOpen = (EconomyUI.instance && EconomyUI.instance.uiActive) || GameState.inPortMissionList;
            _tradeBook.Interactable = haveDude && !gameUiOpen;
            _missionList.Interactable = haveDude && !gameUiOpen;

            string whyNot = !CrewRoleAvailability.HasAwakeCrew(ShipRole.Supercargo) ? "no supercargo awake"
                : gameUiOpen || FreeMouseMode.OtherMenuHoldsCursor ? "close the menu first" : null;
            _opportunities.Interactable = whyNot == null;
            _opportunities.Set(whyNot == null ? "Trading Opportunities" : "Trading Opportunities (" + whyNot + ")");
            var order = Settings.TradeOrder;
            string note = order != null ? Core.TradeOrders.Text(order) : Settings.TradeNote;
            _buyPlan.Visible = order != null && !Core.TradeOrders.IsBought(order);
            if (_buyPlan.Visible)
            {
                // Paid for before the Captain knows it would stay on the dock: the caption says so.
                string cant = gameUiOpen ? "close the menu first" : TradeErrand.WhyNot(out _, out _);
                string dock = cant == null ? TradeErrand.WhyNoLoading() : null;
                _buyPlan.Interactable = cant == null;
                _buyPlan.Set("Buy by the Plan" + (cant != null ? " (" + cant + ")" : dock != null ? " (left on the dock: " + dock + ")" : ""));
            }
            // Shown wherever there is cargo a plan bought, with where it is to be sold when that isn't here.
            _sellPlan.Visible = _planPorts.Count > 0;
            _sellPlan.Interactable = _planCargoHere > 0;
            _sellPlan.Set(_planCargoHere > 0 ? "Sell the Plan (" + _planCargoHere + ")" : "Sell the Plan (for " + string.Join(", ", _planPorts.ToArray()) + ")");
            _buyUnasked.Value = Settings.TradeAutomatic;
            _sellUnasked.Value = Settings.SellAutomatic;
            _tradeNote.Visible = _forgetNote.Visible = note != null;
            if (note != null)
                _tradeNote.Set(note);

            _kept.Set("Kept cargo: " + _keptCargoCount);
            _keepStamps.Value = SupercargoTradeService.ShowKeepStamps;

            _sellAll.Interactable = _canBulkSellUnmarkedCargo;
            _bulkSellReason.Visible = _bulkSellBlockReason != null;
            if (_bulkSellBlockReason != null)
                _bulkSellReason.Set(_bulkSellBlockReason);

            bool loading = CargoLoadService.IsLoadingAll;
            _loadAll.Interactable = !loading && _loadableDockCargoCount > 0;
            _loadAll.Set(loading
                ? "Planning Cargo Loading..."
                : "Load All Dock Cargo" + (_loadableDockCargoCount > 0 ? " (" + _loadableDockCargoCount + ")" : ""));

            _hireDockhands.Value = Settings.HireDockhands;
            _dockhands.Set(Dockhands.StatusLabel());

            RefreshCargoAreaControls();
        }

        private void RefreshCargoAreaControls()
        {
            var area = CargoAreaPainter.GetActiveArea();
            _areaNone.Visible = area == null;
            _areaPanel.Visible = area != null;
            if (area == null)
                return;

            if (area != _statsArea || area.Version != _statsVersion)
            {
                _areaVolume = area.VolumeCubicMeters;
                _statsArea = area;
                _statsVersion = area.Version;
            }

            _areaStats.Set(area.RunCount == 0
                ? "Cargo area: not painted"
                : "Cargo area: " + area.FloorAreaSquareMeters.ToString("0.0") + " sq m, " + _areaVolume.ToString("0.0") + " cu m");

            var mode = CargoAreaPainter.Mode;
            _paint.Set(mode == CargoPaintMode.Paint ? "[Paint]" : "Paint");
            _erase.Set(mode == CargoPaintMode.Erase ? "[Erase]" : "Erase");
            _stop.Interactable = mode != CargoPaintMode.Off;

            bool painting = mode != CargoPaintMode.Off;
            _paintHint.Visible = painting;
            if (painting)
                _paintHint.Set(mode == CargoPaintMode.Paint
                    ? "Walk through the space to use for cargo (" + Plugin.CargoPaintCycleModeKey.Value + " cycles)."
                    : "Walk through space to take out of the cargo area.");
            bool problem = painting && !string.IsNullOrEmpty(CargoAreaPainter.LastProblem);
            _paintProblem.Visible = problem;
            if (problem)
                _paintProblem.Set(CargoAreaPainter.LastProblem);

            _brush.Value = CargoAreaPainter.BrushRadius;
            _stack.Value = area.StackHeight;
            _layerHolds.Value = Settings.LayerEnclosedHolds;
            _standFirstLayer.Value = Settings.StandFirstLayer;
            _overlay.Value = CargoAreaPainter.ShowOverlay;

            RefreshZones(area);
            _clear.Interactable = area.RunCount > 0;
            _clear.Set(Time.realtimeSinceStartup < _confirmClearUntil ? "Confirm Clear" : "Clear Area");
        }

        private void RefreshSnapshotIfNeeded()
        {
            if (Time.realtimeSinceStartup < _nextSnapshotRefreshTime)
                return;

            _nextSnapshotRefreshTime = Time.realtimeSinceStartup + 1f;
            _isCurrentBoatMoored = MooringLocator.IsCurrentBoatMooredFast();
            _isCurrentBoatAnchored = !_isCurrentBoatMoored && MooringLocator.IsCurrentBoatAnchoredFast();
            SupercargoTradeService.TryGetRemoteTradeDude(_isCurrentBoatMoored || _isCurrentBoatAnchored, out _tradeDude);
            _planPorts = SupercargoTradeService.PlanPortsAboard();
            _planCargoHere = _planPorts.Count > 0 ? SupercargoTradeService.PlanCargoToSellHere().Count : 0;
            if (!_isCurrentBoatMoored && !_isCurrentBoatAnchored)
            {
                _keptCargoCount = 0;
                _canBulkSellUnmarkedCargo = false;
                _bulkSellBlockReason = null;
                _loadableDockCargoCount = 0;
                return;
            }

            _loadableDockCargoCount = CargoLoadService.IsLoadingAll ? 0 : CargoLoadService.FindLoadableDockCargo().Count;

            _keptCargoCount = SupercargoTradeService.CountKeptCargoOnCurrentVessel();
            _canBulkSellUnmarkedCargo = SupercargoTradeService.CanBulkSellUnmarkedCargo();
            _bulkSellBlockReason = SupercargoTradeService.GetBulkSellBlockReason();
        }
    }
}
