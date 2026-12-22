// WSL Container Desktop - a WinUI 3 manager for WSL containers.
// Copyright (C) 2026 Michael Hacker
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using WslContainerDesktop.Models;

namespace WslContainerDesktop.Services;

/// <summary>Provides the curated set of one-click stack templates shown in the gallery.</summary>
public interface ITemplateCatalog
{
    /// <summary>All templates: the code-baked built-ins plus the user's stored/imported templates.</summary>
    IReadOnlyList<StackTemplate> Templates { get; }

    /// <summary>Raised when the effective template set changes (a user template was added/edited/removed).</summary>
    event EventHandler? Changed;
}

/// <summary>
/// A static, bundled catalog of popular images and multi-service stacks, merged with the user's own
/// stored and imported templates (see <see cref="IUserTemplateStore"/>). All built-in templates use
/// public images (Docker Hub or Microsoft Container Registry) so they run without registry
/// credentials. Single-container templates prefill the Run dialog; compose templates import as a
/// project. Data services use a named volume so restarts don't lose state; developer sandboxes stay
/// alive with a keep-alive command and mount a persistent <c>/workspace</c> volume.
/// </summary>
public sealed class TemplateCatalog : ITemplateCatalog
{
    private readonly IUserTemplateStore _userTemplates;
    private readonly IReadOnlyList<StackTemplate> _builtIns = Build();

    /// <summary>
    /// Initializes a new <c>TemplateCatalog</c> with the collaborators it needs from dependency injection.
    /// </summary>
    public TemplateCatalog(IUserTemplateStore userTemplates)
    {
        _userTemplates = userTemplates;
        _userTemplates.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raised when stored data changes and bound UI should refresh.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>The built-ins followed by the user's stored/imported templates.</summary>
    public IReadOnlyList<StackTemplate> Templates =>
        _builtIns.Concat(_userTemplates.Templates).ToList();

    private static IReadOnlyList<StackTemplate> Build()
    {
        return new List<StackTemplate>
        {
            // ---- Databases ----
            new()
            {
                Id = "postgres",
                Name = "PostgreSQL",
                Category = "Databases",
                Description = "Postgres 16 relational database on port 5432.",
                Glyph = "\uE7B8",
                Note = "Default credentials: user \"postgres\", password \"postgres\".",
                RunOptions = new RunContainerOptions
                {
                    Image = "postgres:16",
                    Name = "postgres",
                    PortMappings = { "5432:5432" },
                    EnvironmentVariables = { "POSTGRES_PASSWORD=postgres" },
                    Volumes = { "postgres-data:/var/lib/postgresql/data" },
                },
            },
            new()
            {
                Id = "mysql",
                Name = "MySQL",
                Category = "Databases",
                Description = "MySQL 8 relational database on port 3306.",
                Glyph = "\uE7B8",
                Note = "Default credentials: user \"root\", password \"mysql\".",
                RunOptions = new RunContainerOptions
                {
                    Image = "mysql:8",
                    Name = "mysql",
                    PortMappings = { "3306:3306" },
                    EnvironmentVariables = { "MYSQL_ROOT_PASSWORD=mysql" },
                    Volumes = { "mysql-data:/var/lib/mysql" },
                },
            },
            new()
            {
                Id = "mongo",
                Name = "MongoDB",
                Category = "Databases",
                Description = "MongoDB 7 document database on port 27017.",
                Glyph = "\uE7B8",
                RunOptions = new RunContainerOptions
                {
                    Image = "mongo:7",
                    Name = "mongo",
                    PortMappings = { "27017:27017" },
                    Volumes = { "mongo-data:/data/db" },
                },
            },
            new()
            {
                Id = "redis",
                Name = "Redis",
                Category = "Databases",
                Description = "Redis 7 in-memory key-value store on port 6379.",
                Glyph = "\uE7B8",
                RunOptions = new RunContainerOptions
                {
                    Image = "redis:7",
                    Name = "redis",
                    PortMappings = { "6379:6379" },
                    Volumes = { "redis-data:/data" },
                },
            },

            // ---- Web & tools ----
            new()
            {
                Id = "nginx",
                Name = "Nginx",
                Category = "Web & tools",
                Description = "Nginx web server, published on http://localhost:8080.",
                Glyph = "\uE774",
                RunOptions = new RunContainerOptions
                {
                    Image = "nginx:alpine",
                    Name = "nginx",
                    PortMappings = { "8080:80" },
                },
            },
            new()
            {
                Id = "adminer",
                Name = "Adminer",
                Category = "Web & tools",
                Description = "Lightweight database admin UI on http://localhost:8081.",
                Glyph = "\uE774",
                RunOptions = new RunContainerOptions
                {
                    Image = "adminer:latest",
                    Name = "adminer",
                    PortMappings = { "8081:8080" },
                },
            },
            new()
            {
                Id = "minio",
                Name = "MinIO",
                Category = "Web & tools",
                Description = "S3-compatible object storage. API :9000, console http://localhost:9001.",
                Glyph = "\uE7B8",
                Note = "Default credentials: user \"minioadmin\", password \"minioadmin\".",
                RunOptions = new RunContainerOptions
                {
                    Image = "minio/minio:latest",
                    Name = "minio",
                    PortMappings = { "9000:9000", "9001:9001" },
                    EnvironmentVariables =
                    {
                        "MINIO_ROOT_USER=minioadmin",
                        "MINIO_ROOT_PASSWORD=minioadmin",
                    },
                    Volumes = { "minio-data:/data" },
                    Command = "server /data --console-address :9001",
                },
            },
            new()
            {
                Id = "rabbitmq",
                Name = "RabbitMQ",
                Category = "Web & tools",
                Description = "Message broker with management UI on http://localhost:15672.",
                Glyph = "\uE7B8",
                Note = "Default credentials: user \"guest\", password \"guest\".",
                RunOptions = new RunContainerOptions
                {
                    Image = "rabbitmq:3-management",
                    Name = "rabbitmq",
                    PortMappings = { "5672:5672", "15672:15672" },
                    Volumes = { "rabbitmq-data:/var/lib/rabbitmq" },
                },
            },

            // ---- Developer sandboxes ----
            // Language toolchains kept alive with `sleep infinity` so you can open the container's
            // Terminal action and work at a shell. Source lives in a persistent /workspace volume.
            new()
            {
                Id = "dev-python",
                Name = "Python",
                Category = "Developer",
                Description = "Python 3.14 sandbox. Open the Terminal to run python/pip.",
                Glyph = "\uE943",
                Note = "Keep-alive sandbox — open the container's Terminal for a shell. "
                    + "Files persist in the \"python-workspace\" volume at /workspace. "
                    + "Published port 8000 for a dev server (e.g. python -m http.server 8000).",
                RunOptions = new RunContainerOptions
                {
                    Image = "python:3.14",
                    Name = "python-dev",
                    PortMappings = { "8000:8000" },
                    Volumes = { "python-workspace:/workspace" },
                    WorkingDir = "/workspace",
                    Command = "sleep infinity",
                },
            },
            new()
            {
                Id = "dev-node",
                Name = "Node.js",
                Category = "Developer",
                Description = "Node.js 24 LTS sandbox. Open the Terminal to run node/npm.",
                Glyph = "\uE943",
                Note = "Keep-alive sandbox — open the container's Terminal for a shell. "
                    + "Files persist in the \"node-workspace\" volume at /workspace. "
                    + "Published port 3000 for a dev server.",
                RunOptions = new RunContainerOptions
                {
                    Image = "node:24",
                    Name = "node-dev",
                    PortMappings = { "3000:3000" },
                    Volumes = { "node-workspace:/workspace" },
                    WorkingDir = "/workspace",
                    Command = "sleep infinity",
                },
            },
            new()
            {
                Id = "dev-dotnet",
                Name = ".NET SDK",
                Category = "Developer",
                Description = ".NET 10 SDK sandbox. Open the Terminal to run dotnet.",
                Glyph = "\uE943",
                Note = "Keep-alive sandbox — open the container's Terminal for a shell "
                    + "(try \"dotnet new web\"). Files persist in the \"dotnet-workspace\" volume "
                    + "at /workspace. Host port 5080 maps to the ASP.NET Core default port 8080.",
                RunOptions = new RunContainerOptions
                {
                    Image = "mcr.microsoft.com/dotnet/sdk:10.0",
                    Name = "dotnet-dev",
                    PortMappings = { "5080:8080" },
                    Volumes = { "dotnet-workspace:/workspace" },
                    WorkingDir = "/workspace",
                    Command = "sleep infinity",
                },
            },
            new()
            {
                Id = "dev-java",
                Name = "Java",
                Category = "Developer",
                Description = "Temurin 25 LTS JDK sandbox. Open the Terminal to run java/javac.",
                Glyph = "\uE943",
                Note = "Keep-alive sandbox — open the container's Terminal for a shell. "
                    + "Files persist in the \"java-workspace\" volume at /workspace. "
                    + "Host port 8095 forwards to 8080 in the container for a dev server "
                    + "(e.g. Spring Boot), so it does not collide with the Nginx template.",
                RunOptions = new RunContainerOptions
                {
                    Image = "eclipse-temurin:25-jdk",
                    Name = "java-dev",
                    PortMappings = { "8095:8080" },
                    Volumes = { "java-workspace:/workspace" },
                    WorkingDir = "/workspace",
                    Command = "sleep infinity",
                },
            },
            new()
            {
                Id = "dev-go",
                Name = "Go",
                Category = "Developer",
                Description = "Go 1.26 sandbox. Open the Terminal to run go build/run.",
                Glyph = "\uE943",
                Note = "Keep-alive sandbox — open the container's Terminal for a shell. "
                    + "Files persist in the \"go-workspace\" volume at /workspace. "
                    + "Host port 8090 maps to container port 8080 for a dev server.",
                RunOptions = new RunContainerOptions
                {
                    Image = "golang:1.26",
                    Name = "go-dev",
                    PortMappings = { "8090:8080" },
                    Volumes = { "go-workspace:/workspace" },
                    WorkingDir = "/workspace",
                    Command = "sleep infinity",
                },
            },
            new()
            {
                Id = "dev-rust",
                Name = "Rust",
                Category = "Developer",
                Description = "Rust (latest stable) sandbox. Open the Terminal to run cargo/rustc.",
                Glyph = "\uE943",
                Note = "Keep-alive sandbox — open the container's Terminal for a shell "
                    + "(try \"cargo new app\"). Files persist in the \"rust-workspace\" volume "
                    + "at /workspace. Host port 8091 maps to container port 8080 for a dev server.",
                RunOptions = new RunContainerOptions
                {
                    Image = "rust:1",
                    Name = "rust-dev",
                    PortMappings = { "8091:8080" },
                    Volumes = { "rust-workspace:/workspace" },
                    WorkingDir = "/workspace",
                    Command = "sleep infinity",
                },
            },

            new()
            {
                Id = "sqlserver",
                Name = "SQL Server 2025",
                Category = "Databases",
                Description = "SQL Server 2025 Developer edition on port 1433.",
                Glyph = "\uE7B8",
                Note = "Sign in as \"sa\" with password \"Str0ng!Passw0rd\". Change it for anything "
                    + "beyond local development. Accepts the Microsoft EULA on your behalf when launched.",
                RunOptions = new RunContainerOptions
                {
                    Image = "mcr.microsoft.com/mssql/server:2025-latest",
                    Name = "sqlserver",
                    PortMappings = { "1433:1433" },
                    EnvironmentVariables =
                    {
                        "ACCEPT_EULA=Y",
                        "MSSQL_SA_PASSWORD=Str0ng!Passw0rd",
                        "MSSQL_PID=Developer",
                    },
                    Volumes = { "sqlserver-data:/var/opt/mssql" },
                },
            },
            new()
            {
                Id = "azurite",
                Name = "Azurite (Azure Storage)",
                Category = "Azure",
                Description = "Azure Storage emulator: blob 10000, queue 10001, table 10002.",
                Glyph = "\uE7B8",
                Note = "Use the standard development connection string \"UseDevelopmentStorage=true\", "
                    + "or connect Azure Storage Explorer to the local emulator ports.",
                RunOptions = new RunContainerOptions
                {
                    Image = "mcr.microsoft.com/azure-storage/azurite:latest",
                    Name = "azurite",
                    PortMappings = { "10000:10000", "10001:10001", "10002:10002" },
                    Volumes = { "azurite-data:/data" },
                    // Azurite binds loopback by default, which is unreachable from outside the container.
                    Command = "azurite --blobHost 0.0.0.0 --queueHost 0.0.0.0 --tableHost 0.0.0.0 --location /data",
                },
            },
            new()
            {
                Id = "cosmosdb",
                Name = "Cosmos DB emulator",
                Category = "Azure",
                Description = "Azure Cosmos DB (NoSQL) emulator with Data Explorer on http://localhost:1234.",
                Glyph = "\uE7B8",
                // The gateway's own port stays 8081 inside the container; only the host side moves,
                // because 8081 is already taken by the Adminer template.
                Note = "Data Explorer: http://localhost:1234. Connect with endpoint http://localhost:8085 and the "
                    + "well-known emulator key "
                    + "C2y6yDjf5/R+ob0N8A7Cgv30VRDJIWEHLM+4QDU5DE2nQ9nDuVTqobD4b8mGGyPMbIZnqyMsEcaGQy67XIw/Jw==. "
                    + "This vNext emulator serves plain HTTP and supports the NoSQL API in gateway mode.",
                RunOptions = new RunContainerOptions
                {
                    Image = "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-latest",
                    Name = "cosmosdb",
                    PortMappings = { "8085:8081", "1234:1234" },
                },
            },
            new()
            {
                Id = "azuresqldb",
                Name = "Azure SQL Database",
                Category = "Azure",
                Description = "Azure SQL Database container (public preview), default port 14330.",
                Glyph = "\uE7B8",
                // Host port 14330 avoids the SQL Server template's 1433. The port is bound to loopback,
                // as Microsoft's quick start does, because the sign-in password is well known.
                Note = "Default settings use localhost,14330, user \"sa\", and password \"Str0ng!Passw0rd\". "
                    + "Your saved settings or deployment adjustments may differ; check the container's ports "
                    + "and configured password. Change the password for anything beyond local development. "
                    + "Accepts the Microsoft EULA on your behalf when launched.",
                RunOptions = new RunContainerOptions
                {
                    Image = "mcr.microsoft.com/mssql/azure-sql-db-server:latest",
                    Name = "azuresqldb",
                    PortMappings = { "127.0.0.1:14330:1433" },
                    EnvironmentVariables =
                    {
                        "ACCEPT_EULA=Y",
                        "MSSQL_SA_PASSWORD=Str0ng!Passw0rd",
                    },
                    Volumes = { "azuresqldb-data:/var/opt/mssql" },
                },
            },

            // ---- Stacks (multi-service compose) ----
            new()
            {
                Id = "wordpress-mysql",
                Name = "WordPress + MySQL",
                Category = "Stacks",
                Description = "WordPress on http://localhost:8082 backed by a MySQL database.",
                Glyph = "\uE909",
                Kind = StackTemplateKind.Compose,
                ComposeProjectName = "wordpress",
                Note = "WordPress: http://localhost:8082. Complete setup in the browser on first run.",
                ComposeYaml = WordPressMySqlYaml,
            },
            new()
            {
                Id = "postgres-pgadmin",
                Name = "PostgreSQL + pgAdmin",
                Category = "Stacks",
                Description = "Postgres 16 with the pgAdmin 4 web console on http://localhost:8083.",
                Glyph = "\uE909",
                Kind = StackTemplateKind.Compose,
                ComposeProjectName = "pgadmin",
                Note = "pgAdmin: http://localhost:8083 — login admin@example.com / admin. "
                    + "Add a server for host \"db\", user/password postgres.",
                ComposeYaml = PostgresPgAdminYaml,
            },
            new()
            {
                Id = OpenWebUiPlanner.TemplateId,
                Name = "Open WebUI + Ollama",
                Category = "Stacks",
                Description = "Chat UI for local models on http://localhost:8084.",
                Glyph = "\uE909",
                Kind = StackTemplateKind.Compose,
                ComposeProjectName = "openwebui",
                Note = "Open WebUI: http://localhost:8084 — create the admin account on first run. "
                    + "If an Ollama runtime already exists it is reused, and only the web UI is deployed; "
                    + "otherwise one is deployed alongside. Download models from the UI or the Settings page.",
                ComposeYaml = OpenWebUiPlanner.BundledYaml,
            },
            new()
            {
                Id = "servicebus",
                Name = "Service Bus emulator",
                Category = "Azure",
                Description = "Azure Service Bus emulator with its required SQL backend.",
                Glyph = "\uE909",
                Kind = StackTemplateKind.Compose,
                ComposeProjectName = "servicebus",
                // AMQP is offset from 5672 because the RabbitMQ template already claims it.
                Note = "Connection string: \"Endpoint=sb://localhost:5673;SharedAccessKeyName=RootManageSharedAccessKey;"
                    + "SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;\". "
                    + "Starts with namespace \"sbemulatorns\" containing queue.1 and topic.1 "
                    + "(subscription.1, subscription.2, subscription.3). "
                    + "The emulator waits for SQL Server to pass its health check, so first start takes a minute.",
                ComposeYaml = ServiceBusYaml,
            },
            new()
            {
                Id = "eventhubs",
                Name = "Event Hubs emulator",
                Category = "Azure",
                Description = "Azure Event Hubs emulator with its required Azurite and SQL backends.",
                Glyph = "\uE909",
                Kind = StackTemplateKind.Compose,
                ComposeProjectName = "eventhubs",
                Note = "Connection string: \"Endpoint=sb://localhost:5674;SharedAccessKeyName=RootManageSharedAccessKey;"
                    + "SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;\". "
                    + "Starts with namespace \"emulatorns1\" containing event hub \"eh1\" (2 partitions, "
                    + "consumer groups \"cg1\" and \"$default\"). Kafka endpoint: localhost:9092. "
                    + "The emulator waits for SQL Server to pass its health check, so first start takes a minute.",
                ComposeYaml = EventHubsYaml,
            },
        };
    }

    private const string WordPressMySqlYaml = """
        services:
          db:
            image: mysql:8
            environment:
              MYSQL_ROOT_PASSWORD: wordpress
              MYSQL_DATABASE: wordpress
              MYSQL_USER: wordpress
              MYSQL_PASSWORD: wordpress
            volumes:
              - wp-db:/var/lib/mysql
          wordpress:
            image: wordpress:latest
            depends_on:
              - db
            ports:
              - "8082:80"
            environment:
              WORDPRESS_DB_HOST: db
              WORDPRESS_DB_USER: wordpress
              WORDPRESS_DB_PASSWORD: wordpress
              WORDPRESS_DB_NAME: wordpress
            volumes:
              - wp-content:/var/www/html
        volumes:
          wp-db:
          wp-content:
        """;

    private const string PostgresPgAdminYaml = """
        services:
          db:
            image: postgres:16
            environment:
              POSTGRES_PASSWORD: postgres
            volumes:
              - pg-data:/var/lib/postgresql/data
          pgadmin:
            image: dpage/pgadmin4:latest
            depends_on:
              - db
            ports:
              - "8083:80"
            environment:
              PGADMIN_DEFAULT_EMAIL: admin@example.com
              PGADMIN_DEFAULT_PASSWORD: admin
            volumes:
              - pgadmin-data:/var/lib/pgadmin
        volumes:
          pg-data:
          pgadmin-data:
        """;

    /// <summary>
    /// The Service Bus emulator needs a SQL Server it can reach, and exits if SQL is not accepting
    /// connections yet, so startup is gated on a real query rather than on the container merely
    /// existing. The emulator ships a default namespace, so no configuration file has to be mounted.
    /// AMQP is published on 5673 because the RabbitMQ template already publishes 5672.
    /// </summary>
    private const string ServiceBusYaml = """
        services:
          sql:
            image: mcr.microsoft.com/mssql/server:2025-latest
            environment:
              ACCEPT_EULA: "Y"
              MSSQL_SA_PASSWORD: "Str0ng!Passw0rd"
              MSSQL_PID: Developer
            volumes:
              - servicebus-sql:/var/opt/mssql
            healthcheck:
              test: /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P 'Str0ng!Passw0rd' -C -Q 'SELECT 1'
              interval: 10s
              retries: 12
              start_period: 20s
          servicebus:
            image: mcr.microsoft.com/azure-messaging/servicebus-emulator:latest
            depends_on:
              sql:
                condition: service_healthy
            ports:
              - "5673:5672"
              - "5300:5300"
            environment:
              ACCEPT_EULA: "Y"
              SQL_SERVER: sql
              MSSQL_SA_PASSWORD: "Str0ng!Passw0rd"
        volumes:
          servicebus-sql:
        """;

    /// <summary>
    /// The Event Hubs emulator needs both blob/metadata storage (Azurite) and SQL Server. Azurite
    /// must bind 0.0.0.0 or the emulator cannot reach it from another container. Like Service Bus,
    /// the emulator ships a default namespace and AMQP is offset off the RabbitMQ port.
    /// </summary>
    private const string EventHubsYaml = """
        services:
          azurite:
            image: mcr.microsoft.com/azure-storage/azurite:latest
            command: azurite --blobHost 0.0.0.0 --queueHost 0.0.0.0 --tableHost 0.0.0.0 --location /data
            volumes:
              - eventhubs-storage:/data
          sql:
            image: mcr.microsoft.com/mssql/server:2025-latest
            environment:
              ACCEPT_EULA: "Y"
              MSSQL_SA_PASSWORD: "Str0ng!Passw0rd"
              MSSQL_PID: Developer
            volumes:
              - eventhubs-sql:/var/opt/mssql
            healthcheck:
              test: /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P 'Str0ng!Passw0rd' -C -Q 'SELECT 1'
              interval: 10s
              retries: 12
              start_period: 20s
          eventhubs:
            image: mcr.microsoft.com/azure-messaging/eventhubs-emulator:latest
            depends_on:
              azurite:
                condition: service_started
              sql:
                condition: service_healthy
            ports:
              - "5674:5672"
              - "9092:9092"
            environment:
              ACCEPT_EULA: "Y"
              BLOB_SERVER: azurite
              METADATA_SERVER: azurite
              SQL_SERVER: sql
              MSSQL_SA_PASSWORD: "Str0ng!Passw0rd"
        volumes:
          eventhubs-storage:
          eventhubs-sql:
        """;
}
