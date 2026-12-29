using ArchSimulator.Core.Catalog;
using ArchSimulator.Core.Model;
using ArchSimulator.Core.Net;

namespace ArchSimulator.Core.Trace;

// Puerto, cifrado, autenticación y roles en el destino.
public sealed partial class TraceEngine
{
    private bool CheckPort(Node dst)
    {
        var def = ix.Def(dst)!;
        if (def.Prop("listenPorts") is not null)
        {
            if (dst.Get("listenPorts") is not { } lp)
            {
                Add("Protocolo", HopStatus.Info, "Puertos en escucha sin declarar", $"Se supone que {dst.Name} escucha en {_port}.", dst.Id);
                return true;
            }
            var ok = RuleText.PortMatches(lp.Replace(" ", ""), _port);
            Add("Protocolo", ok ? HopStatus.Pass : HopStatus.Fail, ok ? $"Escucha en {_port}" : $"No escucha en {_port}", $"Puertos declarados: {lp}.", dst.Id);
            return ok;
        }
        if (def.Ports.Length == 0)
            return true;
        var match = def.Ports.Any(p => p.Port == _port && p.Proto.Equals(_proto, StringComparison.OrdinalIgnoreCase));
        Add(
            "Protocolo",
            match ? HopStatus.Pass : HopStatus.Fail,
            match ? $"{def.Name} atiende {_proto}/{_port}" : $"{def.Name} no atiende {_proto}/{_port}",
            match ? dst.Name : $"Puertos del servicio: {string.Join(", ", def.Ports.Select(p => $"{p.Proto}/{p.Port}"))}.",
            dst.Id
        );
        return match;
    }

    private Link? TrafficLink(Node from, Node to) =>
        ix.LinksOf(from, LinkKind.Traffic).Concat(ix.LinksOf(from, LinkKind.AgentTool)).FirstOrDefault(l => l.From == from.Id && l.To == to.Id);

    private bool CheckEncryption(Node from, Node to)
    {
        if (TrafficLink(from, to)?.Get("encrypted") is not "false")
            return true;
        Add("Cifrado", HopStatus.Info, "Tráfico sin cifrar", "La conexión funciona, pero está declarada sin cifrado en tránsito.", from.Id, to.Id);
        return true;
    }

    private bool CheckIdentity(Node from, Node to, Node dst)
    {
        var def = ix.Def(dst)!;
        if (def.DataRoles.Length == 0)
            return true;
        var link = TrafficLink(from, to);
        var auth = link?.Get("auth");
        if (auth is null)
        {
            Add(
                "Identidad",
                HopStatus.Unknown,
                "Autenticación sin declarar",
                $"Añade una conexión de tráfico de {from.Name} a {to.Name} e indica cómo se autentica.",
                [from.Id, to.Id],
                $"{link?.Id ?? from.Id}.auth"
            );
            return false;
        }
        if (auth is "key" or "password")
        {
            var off = dst.Get("localAuth") == "disabled";
            Add(
                "Identidad",
                off ? HopStatus.Fail : HopStatus.Info,
                off ? "El servicio rechaza claves" : "Acceso con clave o contraseña",
                off ? $"{dst.Name} tiene deshabilitada la autenticación local. Usa managed identity." : "Funciona, pero obliga a custodiar y rotar un secreto.",
                from.Id,
                dst.Id
            );
            return !off;
        }
        if (auth == "none")
        {
            Add("Identidad", HopStatus.Fail, "Sin autenticación", $"{dst.Name} exige una identidad.", from.Id, dst.Id);
            return false;
        }
        if (auth is "obo" or "userToken")
        {
            Add("Identidad", HopStatus.Info, "Token del usuario", $"El acceso depende de los roles de cada usuario en {dst.Name}.", from.Id, dst.Id);
            return true;
        }
        var principals = Principals(from).ToList();
        if (principals.Count == 1 && from.Get("identity") is "none")
        {
            Add("Identidad", HopStatus.Fail, $"{from.Name} no tiene managed identity", "Asígnale una identidad de sistema o de usuario.", from.Id);
            return false;
        }
        var scopes = ix.Ancestors(dst).Append(dst).Append(to).Select(n => n.Id).ToHashSet();
        if (ix.Governance(dst, "resourceGroup") is { } rg)
            scopes.Add(rg.Id);
        var grants = principals.SelectMany(p => ix.LinksOf(p, LinkKind.Rbac).Where(l => l.From == p.Id && scopes.Contains(l.To))).ToList();
        var good = grants.FirstOrDefault(g => def.DataRoles.Contains(g.Get("role"), StringComparer.OrdinalIgnoreCase));
        if (good is not null)
        {
            Add(
                "Identidad",
                HopStatus.Pass,
                good.Get("role")!,
                $"{ix.Node(good.From)!.Name} tiene un rol de datos en {ix.Node(good.To)!.Name}.",
                good.From,
                good.Id,
                good.To
            );
            return true;
        }
        if (grants.FirstOrDefault(g => g.Get("role") is null) is { } blank)
        {
            Add("Identidad", HopStatus.Unknown, "Rol sin declarar", "Hay una asignación, pero no se indica el rol.", [blank.Id], $"{blank.Id}.role");
            return false;
        }
        Add(
            "Identidad",
            HopStatus.Fail,
            grants.Count > 0 ? $"'{grants[0].Get("role")}' no da acceso a los datos" : "Falta la asignación de rol",
            $"La identidad de {from.Name} necesita un rol de datos en {dst.Name}, por ejemplo {def.DataRoles[0]}.",
            from.Id,
            dst.Id
        );
        return false;
    }

    /// <summary>El recurso y sus identidades de usuario.</summary>
    private IEnumerable<Node> Principals(Node n) => ix.Linked(n, LinkKind.Association, "managedIdentity").Prepend(n);
}
