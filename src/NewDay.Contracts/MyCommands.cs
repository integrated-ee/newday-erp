namespace NewDay.Contracts;

/// <summary>
/// What <c>GET /me/commands</c> answers (spec docs/specs/ui-permissions.md U60-U65): the names of the commands of the
/// caller's contracts that the command access policy accepts from the caller in the named company, and the route
/// operations authorized like commands (<see cref="RouteOperation"/>, e.g. <c>attachment.upload</c>) it accepts, in
/// ordinal order, each once. The web app offers only these; the server still checks every command it receives.
/// </summary>
/// <param name="Commands">Command contract names, e.g. <c>sales.post-invoice</c>.</param>
public sealed record MyCommandsResponse(IReadOnlyList<string> Commands);
