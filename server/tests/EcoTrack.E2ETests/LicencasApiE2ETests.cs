using System.Net;
using System.Net.Http.Json;
using EcoTrack.Application.Empreendimentos;
using EcoTrack.Application.Licencas;
using EcoTrack.Domain.Auth;
using EcoTrack.Domain.Empreendimentos;
using EcoTrack.Domain.Licencas;
using EcoTrack.E2ETests.Infrastructure;

namespace EcoTrack.E2ETests;

[TestClass]
public sealed class LicencasApiE2ETests
{
    private static async Task<Guid> CriarEmpreendimentoAsync(HttpClient clienteAutenticado)
    {
        var sufixo = Guid.NewGuid().ToString("N")[..6];
        var cnpj = Random.Shared.NextInt64(10_000_000_000_000, 99_999_999_999_999).ToString("D14");

        var request = new CriarEmpreendimentoRequest(
            RazaoSocial: $"Empreendimento {sufixo} Ltda",
            NomeFantasia: $"Unidade {sufixo}",
            Cnpj: cnpj,
            Municipio: "Lages",
            Uf: "SC",
            Porte: PorteEmpreendimento.Medio,
            StatusLicenciamento: StatusLicenciamento.EmAnalise
        );

        var response = await clienteAutenticado.PostAsJsonAsync("/api/empreendimentos", request);
        Assert.AreEqual(HttpStatusCode.Created, response.StatusCode);

        var id = await response.Content.ReadFromJsonAsync<Guid>();
        Assert.AreNotEqual(Guid.Empty, id);
        return id;
    }

    [TestMethod]
    public async Task Get_sem_token_deve_retornar_401()
    {
        var client = E2ETestFixture.CriarClienteAnonimo();

        var response = await client.GetAsync("/api/licencas");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Fluxo_licenca_protocolo_e_isolamento_entre_tenants()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var adminA = Guid.NewGuid();
        var adminB = Guid.NewGuid();

        var clienteAdminA = E2ETestFixture.CriarClienteAutenticado(tenantA, adminA, nameof(PerfilUsuario.Administrador));
        var clienteAdminB = E2ETestFixture.CriarClienteAutenticado(tenantB, adminB, nameof(PerfilUsuario.Administrador));

        var empreendimentoIdA = await CriarEmpreendimentoAsync(clienteAdminA);
        var sufixo = Guid.NewGuid().ToString("N")[..8];
        var hojeUtc = DateTime.UtcNow.Date;
        var tipoValido = Enum.GetValues<TipoLicenca>().FirstOrDefault(v => Convert.ToInt32(v) > 0);

        // 1. Criar licença para o empreendimento do Tenant A
        var payloadCriacao = new CriarLicencaRequest(
            EmpreendimentoId: empreendimentoIdA,
            NumeroProcesso: $"PROC-{sufixo}",
            NumeroLicenca: $"LIC-{sufixo}",
            OrgaoEmissor: "IMA",
            Tipo: tipoValido,
            DataEmissao: hojeUtc.AddDays(-30),
            DataValidade: hojeUtc.AddYears(2)
        );

        var postResponse = await clienteAdminA.PostAsJsonAsync("/api/licencas", payloadCriacao);
        var corpoResposta = await postResponse.Content.ReadAsStringAsync();

        Assert.AreEqual(
            HttpStatusCode.Created,
            postResponse.StatusCode,
            $"POST /api/licencas retornou {(int)postResponse.StatusCode} ({postResponse.StatusCode}): {corpoResposta}");

        var licencaId = await postResponse.Content.ReadFromJsonAsync<Guid>();
        Assert.AreNotEqual(Guid.Empty, licencaId);

        // 2. Consultar por ID e por empreendimento no Tenant A vs Tenant B
        var getPorIdA = await clienteAdminA.GetAsync($"/api/licencas/{licencaId}");
        var getPorIdB = await clienteAdminB.GetAsync($"/api/licencas/{licencaId}");
        var getPorEmpreendimentoA = await clienteAdminA.GetAsync($"/api/licencas/por-empreendimento/{empreendimentoIdA}");

        Assert.AreEqual(HttpStatusCode.OK, getPorIdA.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, getPorIdB.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, getPorEmpreendimentoA.StatusCode);

        // 3. Registrar protocolo de renovação
        var protocoloRequest = new RegistrarProtocoloRenovacaoRequest(
            NumeroProtocolo: $"PROT-{sufixo}",
            DataProtocolo: DateTime.UtcNow
        );

        var protocoloResponse = await clienteAdminA.PostAsJsonAsync(
            $"/api/licencas/{licencaId}/protocolo-renovacao",
            protocoloRequest);
        Assert.AreEqual(HttpStatusCode.NoContent, protocoloResponse.StatusCode);

        // 4. Atualizar licença no Tenant A
        var payloadAtualizacao = new AtualizarLicencaRequest(
            EmpreendimentoId: empreendimentoIdA,
            NumeroProcesso: payloadCriacao.NumeroProcesso,
            NumeroLicenca: payloadCriacao.NumeroLicenca,
            OrgaoEmissor: "IMA-SC",
            Tipo: payloadCriacao.Tipo,
            DataEmissao: payloadCriacao.DataEmissao,
            DataValidade: payloadCriacao.DataValidade,
            DiasAntecedenciaRenovacao: 90,
            Status: StatusLicenca.Vigente
        );

        var putResponse = await clienteAdminA.PutAsJsonAsync($"/api/licencas/{licencaId}", payloadAtualizacao);
        Assert.AreEqual(HttpStatusCode.NoContent, putResponse.StatusCode);

        // 5. Excluir licença no Tenant A e validar 404 em seguida
        var deleteResponse = await clienteAdminA.DeleteAsync($"/api/licencas/{licencaId}");
        var getAposDelete = await clienteAdminA.GetAsync($"/api/licencas/{licencaId}");
        Assert.AreEqual(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, getAposDelete.StatusCode);
    }
}