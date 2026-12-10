namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The identity store exactly as Slice 1 shipped it (generated from Slice 1's IdentityDbContext on 6 Nov 2026,
/// before this slice changed anything), and the rows Slice 1's dev seed wrote directly. A database like the
/// one dev Azure has, for the upgrade scenario I34.
/// </summary>
internal static class Slice1IdentityStore
{
    /// <summary>The Slice 1 DDL of the <c>identity</c> schema.</summary>
    public const string Schema = """
        DO $EF$
        BEGIN
            IF NOT EXISTS(SELECT 1 FROM pg_namespace WHERE nspname = 'identity') THEN
                CREATE SCHEMA identity;
            END IF;
        END $EF$;


        CREATE TABLE identity.agent_principals (
            "Id" uuid NOT NULL,
            "TenantId" uuid NOT NULL,
            "ClientId" text NOT NULL,
            "OwnerPersonId" uuid NOT NULL,
            "DisplayName" text NOT NULL,
            "Commands" text[] NOT NULL,
            "Active" boolean NOT NULL,
            CONSTRAINT "PK_agent_principals" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity.clients (
            "ClientId" text NOT NULL,
            "Kind" text NOT NULL,
            "DisplayName" text NOT NULL,
            "TenantId" uuid,
            "PrincipalId" uuid,
            "Active" boolean NOT NULL,
            CONSTRAINT "PK_clients" PRIMARY KEY ("ClientId")
        );


        CREATE TABLE identity.memberships (
            "Id" uuid NOT NULL,
            "TenantId" uuid NOT NULL,
            "PersonId" uuid NOT NULL,
            "Status" text NOT NULL,
            "ValidFrom" date NOT NULL,
            "ValidTo" date,
            "GrantedBy" text NOT NULL,
            CONSTRAINT "PK_memberships" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity."OpenIddictApplications" (
            "Id" text NOT NULL,
            "ApplicationType" character varying(50),
            "ClientId" character varying(100),
            "ClientSecret" text,
            "ClientType" character varying(50),
            "ConcurrencyToken" character varying(50),
            "ConsentType" character varying(50),
            "DisplayName" text,
            "DisplayNames" text,
            "JsonWebKeySet" text,
            "Permissions" text,
            "PostLogoutRedirectUris" text,
            "Properties" text,
            "RedirectUris" text,
            "Requirements" text,
            "Settings" text,
            CONSTRAINT "PK_OpenIddictApplications" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity."OpenIddictScopes" (
            "Id" text NOT NULL,
            "ConcurrencyToken" character varying(50),
            "Description" text,
            "Descriptions" text,
            "DisplayName" text,
            "DisplayNames" text,
            "Name" character varying(200),
            "Properties" text,
            "Resources" text,
            CONSTRAINT "PK_OpenIddictScopes" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity.permission_sets (
            "Id" uuid NOT NULL,
            "TenantId" uuid NOT NULL,
            "Name" text NOT NULL,
            "Commands" text[] NOT NULL,
            "Version" integer NOT NULL,
            CONSTRAINT "PK_permission_sets" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity.persons (
            "Id" uuid NOT NULL,
            "Issuer" text NOT NULL,
            "Subject" text NOT NULL,
            "Email" text NOT NULL,
            "DisplayName" text NOT NULL,
            CONSTRAINT "PK_persons" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity.role_assignments (
            "Id" uuid NOT NULL,
            "TenantId" uuid NOT NULL,
            "PrincipalId" uuid NOT NULL,
            "Role" text NOT NULL,
            "Companies" uuid[],
            "ValidFrom" date NOT NULL,
            "ValidTo" date,
            CONSTRAINT "PK_role_assignments" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity.roles (
            "Id" uuid NOT NULL,
            "TenantId" uuid NOT NULL,
            "Name" text NOT NULL,
            "PermissionSets" text[] NOT NULL,
            CONSTRAINT "PK_roles" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity.tenants (
            "Id" uuid NOT NULL,
            "Slug" text NOT NULL,
            "Name" text NOT NULL,
            CONSTRAINT "PK_tenants" PRIMARY KEY ("Id")
        );


        CREATE TABLE identity."OpenIddictAuthorizations" (
            "Id" text NOT NULL,
            "ApplicationId" text,
            "ConcurrencyToken" character varying(50),
            "CreationDate" timestamp with time zone,
            "Properties" text,
            "Scopes" text,
            "Status" character varying(50),
            "Subject" character varying(400),
            "Type" character varying(50),
            CONSTRAINT "PK_OpenIddictAuthorizations" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_OpenIddictAuthorizations_OpenIddictApplications_Application~" FOREIGN KEY ("ApplicationId") REFERENCES identity."OpenIddictApplications" ("Id")
        );


        CREATE TABLE identity."OpenIddictTokens" (
            "Id" text NOT NULL,
            "ApplicationId" text,
            "AuthorizationId" text,
            "ConcurrencyToken" character varying(50),
            "CreationDate" timestamp with time zone,
            "ExpirationDate" timestamp with time zone,
            "Payload" text,
            "Properties" text,
            "RedemptionDate" timestamp with time zone,
            "ReferenceId" character varying(100),
            "Status" character varying(50),
            "Subject" character varying(400),
            "Type" character varying(150),
            CONSTRAINT "PK_OpenIddictTokens" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_OpenIddictTokens_OpenIddictApplications_ApplicationId" FOREIGN KEY ("ApplicationId") REFERENCES identity."OpenIddictApplications" ("Id"),
            CONSTRAINT "FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId" FOREIGN KEY ("AuthorizationId") REFERENCES identity."OpenIddictAuthorizations" ("Id")
        );


        CREATE UNIQUE INDEX "IX_agent_principals_TenantId_ClientId_OwnerPersonId" ON identity.agent_principals ("TenantId", "ClientId", "OwnerPersonId");


        CREATE UNIQUE INDEX "IX_memberships_TenantId_PersonId" ON identity.memberships ("TenantId", "PersonId");


        CREATE UNIQUE INDEX "IX_OpenIddictApplications_ClientId" ON identity."OpenIddictApplications" ("ClientId");


        CREATE INDEX "IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type" ON identity."OpenIddictAuthorizations" ("ApplicationId", "Status", "Subject", "Type");


        CREATE UNIQUE INDEX "IX_OpenIddictScopes_Name" ON identity."OpenIddictScopes" ("Name");


        CREATE INDEX "IX_OpenIddictTokens_ApplicationId_Status_Subject_Type" ON identity."OpenIddictTokens" ("ApplicationId", "Status", "Subject", "Type");


        CREATE INDEX "IX_OpenIddictTokens_AuthorizationId" ON identity."OpenIddictTokens" ("AuthorizationId");


        CREATE UNIQUE INDEX "IX_OpenIddictTokens_ReferenceId" ON identity."OpenIddictTokens" ("ReferenceId");


        CREATE UNIQUE INDEX "IX_permission_sets_TenantId_Name" ON identity.permission_sets ("TenantId", "Name");


        CREATE UNIQUE INDEX "IX_persons_Issuer_Subject" ON identity.persons ("Issuer", "Subject");


        CREATE INDEX "IX_role_assignments_TenantId_PrincipalId" ON identity.role_assignments ("TenantId", "PrincipalId");


        CREATE UNIQUE INDEX "IX_roles_TenantId_Name" ON identity.roles ("TenantId", "Name");


        CREATE UNIQUE INDEX "IX_tenants_Slug" ON identity.tenants ("Slug");
        """;

    /// <summary>The dev tenant, its two users with active memberships, the two permission sets and roles, and the role assignments, as Slice 1's seed wrote them.</summary>
    public const string DevSeedRows = """
        INSERT INTO identity.tenants ("Id", "Slug", "Name") VALUES ('0d000000-0000-4000-8000-000000000001', 'dev', 'Dev tenant');
        INSERT INTO identity.persons ("Id", "Issuer", "Subject", "Email", "DisplayName") VALUES
            ('0d000000-0000-4000-8000-0000000000a1', 'urn:newday:dev', 'admin@dev', 'admin@dev', 'Dev Admin'),
            ('0d000000-0000-4000-8000-0000000000a2', 'urn:newday:dev', 'accountant@dev', 'accountant@dev', 'Dev Accountant');
        INSERT INTO identity.memberships ("Id", "TenantId", "PersonId", "Status", "ValidFrom", "ValidTo", "GrantedBy") VALUES
            ('01970000-0000-7000-8000-000000000001', '0d000000-0000-4000-8000-000000000001', '0d000000-0000-4000-8000-0000000000a1', 'Active', current_date - 30, NULL, 'dev seed'),
            ('01970000-0000-7000-8000-000000000002', '0d000000-0000-4000-8000-000000000001', '0d000000-0000-4000-8000-0000000000a2', 'Active', current_date - 30, NULL, 'dev seed');
        INSERT INTO identity.permission_sets ("Id", "TenantId", "Name", "Commands", "Version") VALUES
            ('01970000-0000-7000-8000-000000000011', '0d000000-0000-4000-8000-000000000001', 'Everything', ARRAY['*'], 1),
            ('01970000-0000-7000-8000-000000000012', '0d000000-0000-4000-8000-000000000001', 'Bookkeeping', ARRAY['customer.*', 'sales.*'], 1);
        INSERT INTO identity.roles ("Id", "TenantId", "Name", "PermissionSets") VALUES
            ('01970000-0000-7000-8000-000000000021', '0d000000-0000-4000-8000-000000000001', 'Admin', ARRAY['Everything']),
            ('01970000-0000-7000-8000-000000000022', '0d000000-0000-4000-8000-000000000001', 'Accountant', ARRAY['Bookkeeping']);
        INSERT INTO identity.role_assignments ("Id", "TenantId", "PrincipalId", "Role", "Companies", "ValidFrom", "ValidTo") VALUES
            ('01970000-0000-7000-8000-000000000031', '0d000000-0000-4000-8000-000000000001', '0d000000-0000-4000-8000-0000000000a1', 'Admin', NULL, current_date - 30, NULL),
            ('01970000-0000-7000-8000-000000000032', '0d000000-0000-4000-8000-000000000001', '0d000000-0000-4000-8000-0000000000a2', 'Accountant', ARRAY['0d000000-0000-4000-8000-0000000000c1']::uuid[], current_date - 30, NULL);
        """;
}
