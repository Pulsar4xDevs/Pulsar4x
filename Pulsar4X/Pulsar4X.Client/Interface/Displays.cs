using System.Linq;
using System.Numerics;
using ImGuiNET;
using Pulsar4X.Client;
using Stringify = Pulsar4X.Api.Stringify;
using Pulsar4X.Api;

namespace Pulsar4X.Client.Interface;

public class Displays
{
    /// <summary>Snapshot-based gravitational-anomaly display for UI ported to the API galaxy model.</summary>
    public static void GravitationalAnomlay(Pulsar4X.Api.GravSurveyView gravSurvey, Pulsar4X.Api.EntitySnapshot entity, Pulsar4X.Api.IClientSystem system, GlobalUIState uiState)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
        ImGui.TextWrapped("Order a fleet equipped with a gravitational surveyor here. A successful survey may reveal a Jump Point to another system.");
        ImGui.PopStyleColor();

        ImGui.Columns(2, "##anomaly-tooltip", false);
        ImGui.SetColumnWidth(0, 140);

        TooltipLabel("Gravity Survey");
        if(gravSurvey.IsSurveyComplete)
        {
            ImGui.TextColored(Styles.GoodColor, "Complete");
        }
        else if(gravSurvey.HasSurveyStarted)
        {
            PlainText.Colored(Styles.OkColor, "In progress " + gravSurvey.PercentComplete.ToString("0.#") + "%");
        }
        else
        {
            ImGui.TextColored(Styles.BadColor, "Not started");
        }
        ImGui.NextColumn();

        ImGui.Columns(1);
        if (!gravSurvey.IsSurveyComplete)
            IntelDisplay.OfferLine(system, entity.Id, Pulsar4X.Api.IntelKind.Pin, "pin cleared", uiState);
    }

    /// <summary>Snapshot-based ship tooltip: remaining ΔV against full tanks.</summary>
    public static void Ship(Pulsar4X.Api.ThrustView thrust)
    {
        string deltaVStr = Stringify.Velocity(thrust.DeltaVMps) + " Δv";
        float fraction = thrust.MaxDeltaVMps > 0 ? (float)(thrust.DeltaVMps / thrust.MaxDeltaVMps) : 0;
        var size = ImGui.GetContentRegionAvail();
        ImGui.ProgressBar(fraction, new Vector2(size.X, 24), deltaVStr);
    }

    /// <summary>Snapshot-based system-body tooltip.</summary>
    public static void SystemBody(Pulsar4X.Api.EntitySnapshot body, Pulsar4X.Api.IClientSystem system, GlobalUIState uiState)
    {
        var bodyView = body.GetView<Pulsar4X.Api.BodyView>();
        if (bodyView == null) return;

        int? parentId = body.GetView<Pulsar4X.Api.PositionView>()?.ParentId
            ?? body.GetView<Pulsar4X.Api.OrbitView>()?.ParentId;
        if (parentId is int pid && system.GetEntity(pid)?.GetView<Pulsar4X.Api.NameView>() is { } parentName)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Styles.DescriptiveColor);
            PlainText.Wrapped("Orbiting " + parentName.Name);
            ImGui.PopStyleColor();
        }

        ImGui.Columns(2, "##sysbody-tooltip", false);
        ImGui.SetColumnWidth(0, 140);

        TooltipLabel("Colony");
        Pulsar4X.Api.EntitySnapshot? colony = null;
        foreach (var candidate in system.Entities)
        {
            if (candidate.GetView<Pulsar4X.Api.ColonyView>()?.PlanetEntityId == body.Id)
            {
                colony = candidate;
                break;
            }
        }
        if (colony != null)
        {
            var ownerColor = colony.Relation == Pulsar4X.Api.OwnerRelation.Owned ? Styles.GoodColor : Styles.OkColor;
            PlainText.Colored(ownerColor, colony.GetView<Pulsar4X.Api.NameView>()?.Name ?? "Unknown");
        }
        else
        {
            ImGui.TextColored(Styles.NeutralColor, "None");
        }
        ImGui.NextColumn();

        bool isSurveyed = false;
        TooltipLabel("Geo Survey");
        if (body.GetView<Pulsar4X.Api.GeoSurveyView>() is { } geoSurvey)
        {
            // Recon is enough to read the body's basics; crust and the deeper layers add detail.
            isSurveyed = GeoSurveyUi.HasRecon(geoSurvey);
            PlainText.Colored(GeoSurveyDisplay.ToneColor(GeoSurveyUi.SummaryTone(geoSurvey)), GeoSurveyUi.Summary(geoSurvey));
            if (ImGui.IsItemHovered())
                PlainText.Tooltip(GeoSurveyUi.Tooltip(geoSurvey));
        }
        else
        {
            ImGui.TextColored(Styles.NeutralColor, "Not surveyable");
        }
        ImGui.NextColumn();

        if (isSurveyed)
        {
            var atmo = body.GetView<Pulsar4X.Api.AtmosphereView>();

            TooltipLabel("Gravity");
            ImGui.TextUnformatted(Stringify.Velocity(bodyView.GravityMetresPerSec2));
            ImGui.NextColumn();

            TooltipLabel("Temperature");
            double temp = atmo?.SurfaceTemperatureC ?? bodyView.SurfaceTemperatureC;
            ImGui.TextUnformatted(temp.ToString("0.#") + " °C");
            ImGui.NextColumn();

            TooltipLabel("Atmosphere");
            if (atmo != null)
                ImGui.TextUnformatted(Stringify.Quantity(atmo.PressureAtm) + " atm");
            else
                ImGui.TextColored(Styles.NeutralColor, "None");
            ImGui.NextColumn();

            if (atmo != null)
            {
                TooltipLabel("Oxygen");
                var oxygen = atmo.Composition.FirstOrDefault(g => g.Id == CoreIds.Oxygen);
                if (oxygen != null)
                {
                    if (oxygen.PartialPressureAtm > 0.001f)
                        PlainText.Colored(Styles.GoodColor, oxygen.PartialPressureAtm.ToString("0.0##") + " atm");
                    else
                        ImGui.TextColored(Styles.OkColor, "Trace");
                }
                else
                {
                    ImGui.TextColored(Styles.NeutralColor, "None");
                }
                ImGui.NextColumn();

                TooltipLabel("Hydrosphere");
                if (atmo.Hydrosphere)
                    ImGui.TextColored(Styles.GoodColor, "Yes");
                else
                    ImGui.TextColored(Styles.NeutralColor, "No");
                ImGui.NextColumn();
            }

            TooltipLabel("Minerals");
            if (body.HasView<Pulsar4X.Api.MineralDepositsView>())
                PlainText.Colored(GeoSurveyUi.MineralsArePartial(body.GetView<Pulsar4X.Api.GeoSurveyView>()) ? Styles.OkColor : Styles.GoodColor,
                    GeoSurveyUi.MineralsArePartial(body.GetView<Pulsar4X.Api.GeoSurveyView>()) ? "Detected (partial)" : "Detected");
            else
                ImGui.TextColored(Styles.NeutralColor, "None");
            ImGui.NextColumn();

            TooltipLabel("Colonizable");
            if (body.HasView<Pulsar4X.Api.ColonizableView>())
            {
                if (bodyView.SupportsPopulations)
                    ImGui.TextColored(Styles.GoodColor, "Yes");
                else
                    ImGui.TextColored(Styles.OkColor, "Requires infrastructure");
            }
            else
            {
                ImGui.TextColored(Styles.NeutralColor, "No");
            }
            ImGui.NextColumn();
        }

        ImGui.Columns(1);
        if (!isSurveyed)
            IntelDisplay.OfferLine(system, body.Id, Pulsar4X.Api.IntelKind.Geo, "geo chart", uiState);
    }

    /// <summary>Jump point tooltip: where it leads, or that it leads to an unexplored star.</summary>
    public static void JumpPoint(JumpPointView jump, GlobalUIState uiState)
    {
        ImGui.TextUnformatted(JumpPointUi.LeadsTo(jump, uiState.GameClient?.Galaxy));
    }

    /// <summary>Snapshot-based star tooltip.</summary>
    public static void Star(Pulsar4X.Api.StarView star)
    {
        ImGui.Columns(2, "##star-tooltip", false);
        ImGui.SetColumnWidth(0, 140);

        TooltipLabel("Spectral Type");
        ImGui.TextUnformatted(StarText.Kind(star));
        ImGui.NextColumn();

        TooltipLabel("Class");
        ImGui.TextUnformatted(star.SpectralClass ?? "");
        ImGui.NextColumn();

        if (!star.IsBlackHole)
        {
            TooltipLabel("Temperature");
            ImGui.TextUnformatted(star.SurfaceTemperatureC.ToString("#,##0") + " °C");
            ImGui.NextColumn();
        }

        TooltipLabel("Luminosity");
        ImGui.TextUnformatted(StarText.Luminosity(star.Luminosity) + (star.Luminosity > 0 ? " L☉" : ""));
        ImGui.NextColumn();

        if (star.HighEnergyLuminosity > 0)
        {
            TooltipLabel(star.IsPulsar ? "Beams" : "X-rays");
            ImGui.TextUnformatted(StarText.Luminosity(star.HighEnergyLuminosity) + " L☉");
            ImGui.NextColumn();
        }

        if (star.SpinPeriodS > 0)
        {
            TooltipLabel("Spin");
            ImGui.TextUnformatted(StarText.Spin(star.SpinPeriodS));
            ImGui.NextColumn();
        }

        TooltipLabel("Habitable Zone");
        ImGui.TextUnformatted(StarText.HabitableZone(star));
        ImGui.NextColumn();

        ImGui.Columns(1);
    }

    /// <summary>
    /// Display tooltip for a ship.
    /// </summary>
    /// <param name="state"></param>
    /// <param name="shipInfoDB"></param>
    /// <param name="massVolumeDB"></param>
    /// <param name="positionDB"></param>

    private static void TooltipLabel(string text)
    {
        PlainText.Colored(Styles.DescriptiveColor, text);
        ImGui.NextColumn();
    }
}
