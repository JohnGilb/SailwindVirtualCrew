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
        // one for layering, one for trading opportunities.
        protected override Rect DefaultRect => new Rect(880, 340, 300, ButtonHeight * 18 + 32f + 40f);

        private float _nextSnapshotRefreshTime;
        private int _keptCargoCount;
        private bool _canBulkSellUnmarkedCargo;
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
        private KitButton _tradeBook, _missionList, _sellAll, _loadAll, _opportunities, _buyPlan, _forgetNote;
        private KitLabel _areaNone, _areaStats, _paintHint, _paintProblem;
        private KitPanel _areaPanel;
        private KitButton _paint, _erase, _stop, _clear;
        private KitSlider _brush, _stack;
        private KitToggle _overlay, _keepStamps, _hireDockhands, _layerHolds, _standFirstLayer, _buyUnasked;
        private KitLabel _dockhands;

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
            _forgetNote = body.Button("Strike Out the Plan", () => Settings.NoteTrade(null));
            _buyUnasked = body.Toggle("Buy by the plan without asking", Settings.TradeAutomatic, v => Settings.TradeAutomatic = v);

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
            _buyUnasked.Value = Settings.TradeAutomatic;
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
