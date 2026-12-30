namespace ArchSimulator.Core.Catalog;

public enum Category
{
    Contenedor,
    Externo,
    Red,
    Computo,
    Datos,
    Analitica,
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

public sealed record PropDef(string Key, string Label, PropType Type, string[]? Options = null, string? Help = null)
{
    /// <summary>Nombres de las opciones, en el mismo orden, si no se entienden por sí solas.</summary>
    public string[]? Names { get; init; }

    /// <summary>Valores habituales de un texto libre. No obligan: se admite cualquier otro.</summary>
    public string[] Suggestions { get; init; } = [];

    /// <summary>El valor como se lee en pantalla. Nulo si no está declarado.</summary>
    public string? Show(string? value) =>
        value is null ? null
        : Type == PropType.Bool && value is "true" or "false" ? (value == "true" ? "Sí" : "No")
        : Names is not null && Options is not null && Array.IndexOf(Options, value) is >= 0 and var i ? Names[i]
        : value;
}

public sealed record ServiceDefinition(string Id, string Name, Category Category, Placement Placement)
{
    public string Icon { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsContainer { get; init; }

    /// <summary>Recurso con red propia que además contiene a otros: Foundry, AKS y el entorno de Container Apps.</summary>
    public bool IsHost { get; init; }

    /// <summary>Se dibuja como icono hasta que se abre para ver o colocar lo que ejecuta.</summary>
    public bool Expandable { get; init; }

    /// <summary>Solo agrupa: ni recibe tráfico ni cuenta como carga.</summary>
    public bool IsGroup => IsContainer && !IsHost;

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

    /// <summary>Puede desplegarse en una subnet en algún plan. El plan concreto lo comprueba <see cref="NetworkSupport"/>.</summary>
    public bool CanInject => NetworkProfiles.Of(Id, NetKind.Injection).Any();

    /// <summary>Puede salir por una subnet en algún plan.</summary>
    public bool CanIntegrate => NetworkProfiles.Of(Id, NetKind.Integration).Any();

    /// <summary>Roles de datos, de menor a mayor privilegio.</summary>
    public string[] DataRoles { get; init; } = [];
    public bool IsL7Proxy { get; init; }
    public string LearnUrl { get; init; } = "";

    public PropDef? Prop(string key) => Props.FirstOrDefault(p => p.Key == key);
}
