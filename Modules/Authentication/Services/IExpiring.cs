namespace MerakiMcp.Modules.Authentication.Services;

internal interface IExpiring {
    long Expires { get; }
}
