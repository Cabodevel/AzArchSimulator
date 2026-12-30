using ArchSimulator.Core.Availability;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Rules;

namespace ArchSimulator.Shared.Editor;

public sealed partial class EditorState
{
    private Report? _availabilityOf,
        _outageOf;
    private AvailabilityReport? _availability;
    private Outage? _outage;
    private OutageReport? _outageReport;

    /// <summary>Se calcula al pedirlo, una vez por cada cambio del diseño.</summary>
    public AvailabilityReport Availability
    {
        get
        {
            if (_availability is null || !ReferenceEquals(_availabilityOf, Report))
                (_availability, _availabilityOf) = (AvailabilityReport.Of(Arch), Report);
            return _availability;
        }
    }

    /// <summary>La caída que se está simulando. Nulo si no hay ninguna, o si lo que caía ya no existe.</summary>
    public OutageReport? Outage
    {
        get
        {
            if (_outage is null)
                return null;
            if (!ReferenceEquals(_outageOf, Report))
            {
                _outageOf = Report;
                if (_outage.Kind == OutageKind.Service && Arch.Find(_outage.Target) is null)
                    _outage = null;
                _outageReport = _outage is null ? null : OutageReport.Simulate(Arch, _outage, Availability);
            }
            return _outageReport;
        }
    }

    public void SimulateOutage(Outage? outage)
    {
        _outage = outage;
        _outageOf = null;
        _outageReport = null;
        // Las dos cosas pintan los mismos iconos.
        if (outage is not null)
        {
            if (Tracing)
                DocumentVersion++;
            Tracing = false;
            Trace = [];
        }
        Notify();
    }

    /// <summary>Lo que puede caer: servicios por los que pasa algún flujo.</summary>
    public IEnumerable<Node> Breakable =>
        Availability.Flows.SelectMany(f => f.Parts.Select(p => p.Node).Concat(f.Stops)).Where(n => n.Service is not "internet").Distinct().OrderBy(n => n.Name);
}
