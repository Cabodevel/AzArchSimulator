namespace ArchSimulator.Core.Catalog;

public enum Category
{
    Contenedor,
    Externo,
    Red,
    Computo,
    Datos,
    Integracion,
    IA,
    Identidad,
    Operacion,
}

public enum PropType
{
    Text,
    Bool,
    Enum,
    Int,
    Cidr,
    CidrList,
    Lines,
}

/// <summary>Injected: vive en una subnet. Paas: endpoint público y private endpoint. Global: borde o sin red propia.</summary>
public enum Placement
{
    None,
    Injected,
    Paas,
    Global,
}

public sealed record PropDef(string Key, string Label, PropType Type, string[]? Options = null, string? Help = null);

public sealed record ServiceDefinition(string Id, string Name, Category Category, Placement Placement)
{
    public string Icon { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsContainer { get; init; }

    /// <summary>Contenedores válidos como padre. Vacío: cualquiera.</summary>
    public string[] Parents { get; init; } = [];
    public PropDef[] Props { get; init; } = [];
    public (string Proto, int Port)[] Ports { get; init; } = [];
    public string[] PrivateDnsZones { get; init; } = [];
    public string? PublicSuffix { get; init; }
    public string? ServiceEndpoint { get; init; }
    public string? ServiceTag { get; init; }

    /// <summary>Nombre obligatorio de la subnet dedicada.</summary>
    public string? SubnetName { get; init; }

    /// <summary>Prefijo máximo admitido (la subnet no puede ser más pequeña).</summary>
    public int? MinSubnetPrefix { get; init; }
    public string? Delegation { get; init; }

    /// <summary>Puede desplegarse en una subnet además de usarse como PaaS.</summary>
    public bool CanInject { get; init; }
    public bool CanIntegrate { get; init; }

    /// <summary>Roles de datos, de menor a mayor privilegio.</summary>
    public string[] DataRoles { get; init; } = [];
    public bool IsL7Proxy { get; init; }
    public string LearnUrl { get; init; } = "";

    public PropDef? Prop(string key) => Props.FirstOrDefault(p => p.Key == key);
}
