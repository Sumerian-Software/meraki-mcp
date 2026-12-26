using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http.HttpResults;
using MerakiMcp.Modules.Authentication.Endpoints;
using MerakiMcp.Modules.Common.Models;
using MerakiMcp.Modules.Meraki.SignIn;
using MerakiMcp.Modules.Web.Pages;

namespace MerakiMcp.Modules.Web;

/// <summary>The server-rendered browser pages.</summary>
internal static class ServerPages {
    internal static IResult Password(AppConfig config, string state, string? requester, string? email = null, string? error = null) =>
        Render<PasswordPage>(config, new() {
            [nameof(PasswordPage.Action)] = SignInEndpoints.PasswordUrl(config),
            [nameof(PasswordPage.State)] = state,
            [nameof(PasswordPage.Requester)] = requester,
            [nameof(PasswordPage.Email)] = email,
            [nameof(PasswordPage.Error)] = error
        }, Status(error));

    internal static IResult Code(AppConfig config, string state, MerakiCodeSource source, string? error = null) =>
        Render<CodePage>(config, new() {
            [nameof(CodePage.Action)] = SignInEndpoints.CodeUrl(config),
            [nameof(CodePage.State)] = state,
            [nameof(CodePage.Hint)] = source switch {
                MerakiCodeSource.Sms => "Meraki sent a code to your phone.",
                MerakiCodeSource.Email => "Meraki sent a code to your email address.",
                _ => "Open your authenticator app and enter the code for Meraki."
            },
            [nameof(CodePage.Error)] = error
        }, Status(error));

    internal static IResult Expired(AppConfig config) => Message(config, "Sign-in link expired",
        "Start the sign-in again from your MCP client.", status: StatusCodes.Status400BadRequest);

    internal static IResult Success(AppConfig config) => Message(config, "Signed in to Meraki",
        "You can close this tab. Go back to your MCP client and retry your request.", tone: "ok");

    internal static IResult Reconnect(AppConfig config) => Message(config, "Reconnect to sign in",
        "To sign in again, disconnect and reconnect the Meraki connector in your MCP client.");

    internal static IResult DesktopStatus(AppConfig config, bool authenticated, string loginUrl) =>
        Render<StatusPage>(config, new() {
            [nameof(StatusPage.Authenticated)] = authenticated,
            [nameof(StatusPage.LoginUrl)] = loginUrl,
            [nameof(StatusPage.MerakiUrl)] = config.Meraki.Url
        });

    private static RazorComponentResult<MessagePage> Message(
        AppConfig config, string title, string message, string? tone = null, int status = StatusCodes.Status200OK) =>
        Render<MessagePage>(config, new() {
            [nameof(MessagePage.Title)] = title,
            [nameof(MessagePage.Message)] = message,
            [nameof(MessagePage.Tone)] = tone
        }, status);

    private static RazorComponentResult<TPage> Render<TPage>(
        AppConfig config, Dictionary<string, object?> parameters, int status = StatusCodes.Status200OK) where TPage : IComponent {
        parameters[nameof(ServerPage.AssetsUrl)] = PageAssets.BaseUrl(config);
        return new RazorComponentResult<TPage>(parameters) { StatusCode = status };
    }

    private static int Status(string? error) => error is null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;
}
