using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using EcoTrack.Application.Auth;
using EcoTrack.Domain.Auth;
using EcoTrack.E2ETests.Infrastructure;

namespace EcoTrack.E2ETests;

[TestClass]
public sealed class AuthApiE2ETests
{
    private static string? ExtrairToken(string jsonResposta)
    {
        using var doc = JsonDocument.Parse(jsonResposta);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.String)
            return root.GetString();

        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var nomeProp in new[] { "token", "accessToken", "jwt", "valor", "value" })
            {
                if (root.TryGetProperty(nomeProp, out var prop) && prop.ValueKind == JsonValueKind.String)
                    return prop.GetString();

                var pascal = char.ToUpperInvariant(nomeProp[0]) + nomeProp[1..];
                if (root.TryGetProperty(pascal, out var propPascal) && propPascal.ValueKind == JsonValueKind.String)
                    return propPascal.GetString();
            }
        }

        return null;
    }

    [TestMethod]
    public async Task Me_sem_token_deve_retornar_401()
    {
        var client = E2ETestFixture.CriarClienteAnonimo();

        var response = await client.GetAsync("/api/auth/me");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Login_credenciais_invalidas_deve_retornar_401_ou_400()
    {
        var client = E2ETestFixture.CriarClienteAnonimo();

        // Ajuste os argumentos conforme o construtor de AutenticarUsuarioCommand
        var commandInvalido = new AutenticarUsuarioCommand(
            Email: "nao-existe@ecotrack.test",
            Senha: "SenhaErrada!123"
        );

        var response = await client.PostAsJsonAsync("/api/auth/login", commandInvalido);

        Assert.IsTrue(
            response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest,
            $"Esperado 401 ou 400, mas recebeu {(int)response.StatusCode} ({response.StatusCode}).");
    }

    [TestMethod]
    public async Task Fluxo_registrar_login_me_membro_e_logout()
    {
        var client = E2ETestFixture.CriarClienteAnonimo();
        var sufixo = Guid.NewGuid().ToString("N")[..8];
        var emailAdmin = $"admin.{sufixo}@ecotrack.test";
        var senha = "SenhaForte!2026";

        // 1. Registrar usuário/organização (ajuste os argumentos conforme CadastrarUsuarioCommand)
        var registroCommand = new CadastrarUsuarioCommand(
            Nome: $"Admin {sufixo}",
            Email: emailAdmin,
            Senha: senha,
            NomeOrganizacao: $"Organizacao {sufixo}"
        );

        var registroResp = await client.PostAsJsonAsync("/api/auth/registrar", registroCommand);
        var corpoRegistro = await registroResp.Content.ReadAsStringAsync();
        Assert.AreEqual(
            HttpStatusCode.Created,
            registroResp.StatusCode,
            $"POST /api/auth/registrar retornou {(int)registroResp.StatusCode}: {corpoRegistro}");

        // 2. Login com credenciais válidas
        var loginCommand = new AutenticarUsuarioCommand(
            Email: emailAdmin,
            Senha: senha
        );

        var loginResp = await client.PostAsJsonAsync("/api/auth/login", loginCommand);
        var corpoLogin = await loginResp.Content.ReadAsStringAsync();
        Assert.AreEqual(
            HttpStatusCode.OK,
            loginResp.StatusCode,
            $"POST /api/auth/login retornou {(int)loginResp.StatusCode}: {corpoLogin}");

        var token = ExtrairToken(corpoLogin);
        Assert.IsFalse(string.IsNullOrWhiteSpace(token), $"Não foi possível extrair o token de: {corpoLogin}");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // 3. Consultar /api/auth/me autenticado
        var meResp = await client.GetAsync("/api/auth/me");
        Assert.AreEqual(HttpStatusCode.OK, meResp.StatusCode);

        // 4. Cadastrar membro no mesmo tenant como Administrador
        var membroRequest = new CadastrarMembroRequest(
            Nome: $"Membro {sufixo}",
            Email: $"membro.{sufixo}@ecotrack.test",
            Senha: senha,
            Perfil: nameof(PerfilUsuario.Analista)
        );

        var membroResp = await client.PostAsJsonAsync("/api/auth/membros", membroRequest);
        var corpoMembro = await membroResp.Content.ReadAsStringAsync();
        Assert.AreEqual(
            HttpStatusCode.Created,
            membroResp.StatusCode,
            $"POST /api/auth/membros retornou {(int)membroResp.StatusCode}: {corpoMembro}");

        // 5. Logout revoga o token atual
        var logoutResp = await client.PostAsync("/api/auth/logout", content: null);
        Assert.AreEqual(HttpStatusCode.NoContent, logoutResp.StatusCode);

        // Se o pipeline validar TBTokensRevogados no JWT Bearer, /api/auth/me após logout deve retornar 401
        var meAposLogout = await client.GetAsync("/api/auth/me");
        Assert.AreEqual(HttpStatusCode.Unauthorized, meAposLogout.StatusCode);
    }
}