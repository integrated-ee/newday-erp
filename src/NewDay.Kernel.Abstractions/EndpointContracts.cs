namespace NewDay.Kernel;

/// <summary>
/// An HTTP endpoint outside the generic command and read surface that a module serves, declared as data so the
/// generated OpenAPI describes it from its C# records like every other contract (design rule 5; spec
/// <c>docs/specs/platform-hooks-invites.md</c> section 3, #285). Metadata only: the route itself is still mapped by
/// the host or the module's hook.
/// </summary>
/// <param name="Method">The HTTP method: <c>GET</c>, <c>POST</c>, <c>PUT</c>, <c>PATCH</c> or <c>DELETE</c>.</param>
/// <param name="Path">The route template, starting with <c>/</c>, e.g. <c>/api/identity/invitations/{invitationId}/link</c>.</param>
/// <param name="OperationId">The OpenAPI operation id; unique across modules.</param>
/// <param name="Summary">A short title.</param>
/// <param name="Description">What the endpoint does.</param>
/// <param name="Request">The C# record of the JSON request body; null for none.</param>
/// <param name="Response">The C# record of the 200 answer; null for none.</param>
/// <param name="ResponseDescription">The description of the 200 answer.</param>
/// <param name="Parameters">The path parameters: exactly the <c>{name}</c>s of <paramref name="Path"/>.</param>
/// <param name="Refusals">The error answers, each with the <c>ErrorResponse</c> body.</param>
public sealed record EndpointContract(
    string Method,
    string Path,
    string OperationId,
    string Summary,
    string Description,
    Type? Request,
    Type? Response,
    string ResponseDescription,
    IReadOnlyList<EndpointParameter> Parameters,
    IReadOnlyList<EndpointRefusal> Refusals)
{
    /// <summary>
    /// The C# record whose members are the query parameters, in member order (spec
    /// <c>docs/specs/generated-module-routes.md</c>): camelCase names, a nullable member is optional, a list member is
    /// repeatable; null for none.
    /// </summary>
    public Type? Query { get; init; }

    /// <summary>
    /// The route operation the caller must be permitted (<c>ICommandAccessPolicy.CheckOperation</c>), e.g.
    /// <c>reporting.read</c>; null when the handler authorizes the caller itself.
    /// </summary>
    public string? Operation { get; init; }

    /// <summary>
    /// What <see cref="Operation"/> is called where a person reads of it, by language (<c>en</c>, <c>et</c>): in a missing
    /// permission, in an approval (spec <c>docs/specs/approval-review-card.md</c> RVA37). Needed for the operation of an
    /// <see cref="InternalCommandAttribute.ApproverOperation"/>; null for none.
    /// </summary>
    public IReadOnlyDictionary<string, string>? OperationLabels { get; init; }

    /// <summary>True when the endpoint only reads and agents may use it: it becomes an MCP read tool named by <see cref="OperationId"/>.</summary>
    public bool AgentReadable { get; init; }

    /// <summary>The multipart file the route takes (spec docs/specs/mcp-parity.md decision 5); null for none.</summary>
    public EndpointUpload? Upload { get; init; }

    /// <summary>The 200 answer is a file of one of these media types (spec mcp-parity decision 6); null for a JSON answer.</summary>
    public EndpointBinary? Binary { get; init; }

    /// <summary>
    /// True when the route changes state only through commands it runs with the gateway and agents may use it: it becomes
    /// an MCP tool with <c>readOnlyHint</c> false (spec mcp-parity decision 8).
    /// </summary>
    public bool AgentWritable { get; init; }

    /// <summary>
    /// The command whose permission the route checks (<c>ICommandAccessPolicy.Check</c>), for routes authorized by a
    /// command rather than a route operation; null for none (spec mcp-parity decision 8).
    /// </summary>
    public string? Command { get; init; }
}

/// <summary>The multipart file of an <see cref="EndpointContract"/> (spec docs/specs/mcp-parity.md decision 5).</summary>
/// <param name="Field">The multipart file field.</param>
/// <param name="MaxBytes">The largest file over REST.</param>
/// <param name="Form">The record of the other multipart fields; null for none.</param>
public sealed record EndpointUpload(string Field, long MaxBytes, Type? Form);

/// <summary>A file answer of an <see cref="EndpointContract"/> (spec docs/specs/mcp-parity.md decision 6).</summary>
/// <param name="MediaTypes">The media types the answer may have.</param>
public sealed record EndpointBinary(IReadOnlyList<string> MediaTypes);

/// <summary>A path parameter of an <see cref="EndpointContract"/>.</summary>
/// <param name="Name">The name, as written between braces in the path.</param>
/// <param name="Type">The C# type the value has (its schema comes from it; a <see cref="Guid"/> is a <c>uuid</c> string).</param>
/// <param name="Description">What it is.</param>
public sealed record EndpointParameter(string Name, Type Type, string Description);

/// <summary>An error answer of an <see cref="EndpointContract"/>.</summary>
/// <param name="Status">The HTTP status code, e.g. 403.</param>
/// <param name="Description">When it is given, naming the error codes.</param>
public sealed record EndpointRefusal(int Status, string Description);

/// <summary>An endpoint contract with the module that declared it.</summary>
/// <param name="Module">The module's name.</param>
/// <param name="Contract">The contract.</param>
public sealed record RegisteredEndpoint(string Module, EndpointContract Contract);
