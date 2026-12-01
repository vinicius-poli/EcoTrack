using System.Net;
using System.Net.Http.Json;
using EcoTrack.Application.Empreendimentos;
using EcoTrack.Domain.Auth;
using EcoTrack.Domain.Empreendimentos;
using EcoTrack.E2ETests.Infrastructure;

namespace EcoTrack.E2ETests;

[TestClass]
public sealed class EmpreendimentosApiE2ETests
{
    private static CriarEmpreendimentoRequest CriarPayloadValido(string? cnpj = null, string municipio = "Lages")
    {
        var sufixo = Guid.NewGuid().ToString("N")[..6];
        var cnpjGerado = cnpj ?? Random.Shared.NextInt64(10_000_000_000_000, 99_999_999_999_999).ToString("D14");

        return new CriarEmpreendimentoRequest(
            RazaoSocial: $"Planta Industrial {sufixo} Ltda",
            NomeFantasia: $"Unidade {sufixo}",
            Cnpj: cnpjGerado,
            Municipio: municipio,
            Uf: "SC",
            Porte: PorteEmpreendimento.Medio,
            StatusLicenciamento: StatusLicenciamento.EmAnalise
        );
    }

    [TestMethod]
    public async Task Get_sem_token_deve_retornar_401()
    {
        var client = E2ETestFixture.CriarClienteAnonimo();

        var response = await client.GetAsync("/api/empreendimentos");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Fluxo_crud_completo_e_isolamento_entre_tenants()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var adminA = Guid.NewGuid();
        var adminB = Guid.NewGuid();

        var clienteAdminA = E2ETestFixture.CriarClienteAutenticado(tenantA, adminA, nameof(PerfilUsuario.Administrador));
        var clienteAdminB = E2ETestFixture.CriarClienteAutenticado(tenantB, adminB, nameof(PerfilUsuario.Administrador));

        // 1. Criar no Tenant A
        var payloadCriacao = CriarPayloadValido(municipio: "Rio do Sul");
        var postResponse = await clienteAdminA.PostAsJsonAsync("/api/empreendimentos", payloadCriacao);
        Assert.AreEqual(HttpStatusCode.Created, postResponse.StatusCode);

        var idCriado = await postResponse.Content.ReadFromJsonAsync<Guid>();
        Assert.AreNotEqual(Guid.Empty, idCriado);

        // 2. Consultar no Tenant A (deve encontrar) e no Tenant B (deve retornar 404 por isolamento de tenant)
        var getTenantA = await clienteAdminA.GetAsync($"/api/empreendimentos/{idCriado}");
        var getTenantB = await clienteAdminB.GetAsync($"/api/empreendimentos/{idCriado}");
        Assert.AreEqual(HttpStatusCode.OK, getTenantA.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, getTenantB.StatusCode);

        // 3. Atualizar no Tenant A
        var payloadAtualizacao = new AtualizarEmpreendimentoRequest(
            RazaoSocial: "Planta Industrial Atualizada S.A.",
            NomeFantasia: "Unidade Atualizada",
            Cnpj: payloadCriacao.Cnpj,
            Municipio: "Trombudo Central",
            Uf: "SC",
            Porte: PorteEmpreendimento.Medio,
            StatusLicenciamento: StatusLicenciamento.Licenciado
        );

        var putResponse = await clienteAdminA.PutAsJsonAsync($"/api/empreendimentos/{idCriado}", payloadAtualizacao);
        Assert.AreEqual(HttpStatusCode.NoContent, putResponse.StatusCode);

        // 4. Excluir no Tenant A e confirmar 404 após exclusão
        var deleteResponse = await clienteAdminA.DeleteAsync($"/api/empreendimentos/{idCriado}");
        var getAposDelete = await clienteAdminA.GetAsync($"/api/empreendimentos/{idCriado}");
        Assert.AreEqual(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, getAposDelete.StatusCode);
    }
}