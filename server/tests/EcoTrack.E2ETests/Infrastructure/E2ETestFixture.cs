using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using EcoTrack.Infrastructure.Auth;
using EcoTrack.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Testcontainers.MsSql;

namespace EcoTrack.E2ETests.Infrastructure;

[TestClass]
public sealed class E2ETestFixture
{
    public const string TestIssuer = "EcoTrack.Test";
    public const string TestAudience = "EcoTrack.Clients.Test";
    public const string TestSigningKey = "chave-super-secreta-para-testes-e2e-ecotrack-2026-32bytes!";

    private static MsSqlContainer? _sqlContainer;
    private static EcoTrackWebApplicationFactory? _factory;
    private static string? _storagePath;

    public static EcoTrackWebApplicationFactory Factory =>
        _factory ?? throw new InvalidOperationException("E2ETestFixture não foi inicializada.");

    public static string StoragePath =>
        _storagePath ?? throw new InvalidOperationException("StoragePath de teste não foi inicializado.");

    [AssemblyInitialize]
    public static async Task AssemblyInitializeAsync(TestContext _)
    {
        _sqlContainer = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .Build();

        await _sqlContainer.StartAsync();

        _storagePath = Path.Combine(
            Path.GetTempPath(),
            "EcoTrack.E2ETests.Storage",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_storagePath);

        _factory = new EcoTrackWebApplicationFactory(
            _sqlContainer.GetConnectionString(),
            _storagePath);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EcoTrackDbContext>();
        await db.Database.MigrateAsync();
    }

    [AssemblyCleanup]
    public static async Task AssemblyCleanupAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
            _factory = null;
        }

        if (!string.IsNullOrWhiteSpace(_storagePath) && Directory.Exists(_storagePath))
        {
            try
            {
                Directory.Delete(_storagePath, recursive: true);
            }
            catch (IOException)
            {
                // Ignora bloqueio transitório de arquivo no Windows ao encerrar a suíte
            }
        }

        if (_sqlContainer is not null)
        {
            await _sqlContainer.DisposeAsync();
            _sqlContainer = null;
        }
    }

    public static HttpClient CriarClienteAnonimo() => Factory.CreateClient();

    public static HttpClient CriarClienteAutenticado(Guid tenantId, Guid userId, string role)
    {
        var client = Factory.CreateClient();
        var token = GerarJwt(tenantId, userId, role);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static string GerarJwt(Guid tenantId, Guid userId, string role)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(JwtRegisteredClaimNames.Email, $"user-{userId:N}@ecotrack.test"),
            new("tenant_id", tenantId.ToString()),
            new("role", role)
        };

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: TestIssuer,
            audience: TestAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public sealed class EcoTrackWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        private readonly string _storageBasePath;

        public EcoTrackWebApplicationFactory(string connectionString, string storageBasePath)
        {
            _connectionString = connectionString;
            _storageBasePath = storageBasePath;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");

            builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
            builder.UseSetting("EvidenciaStorage:BasePath", _storageBasePath);
            builder.UseSetting("NewRelic:LicenseKey", "test-newrelic-license-key-e2e");
            builder.UseSetting($"{JwtOptions.SectionName}:Issuer", TestIssuer);
            builder.UseSetting($"{JwtOptions.SectionName}:Audience", TestAudience);
            builder.UseSetting($"{JwtOptions.SectionName}:SigningKey", TestSigningKey);
            builder.UseSetting($"{JwtOptions.SectionName}:ExpiresInMinutes", "60");

            builder.ConfigureServices(services =>
            {
                var descriptor = services.SingleOrDefault(
                    d => d.ServiceType == typeof(DbContextOptions<EcoTrackDbContext>));
                if (descriptor is not null)
                    services.Remove(descriptor);

                services.AddDbContext<EcoTrackDbContext>(options =>
                    options.UseSqlServer(_connectionString));
            });
        }
    }
}