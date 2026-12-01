using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using EcoTrack.Application.Condicionantes;
using EcoTrack.Application.Empreendimentos;
using EcoTrack.Application.Licencas;
using EcoTrack.Domain.Auth;
using EcoTrack.Domain.Condicionantes;
using EcoTrack.Domain.Empreendimentos;
using EcoTrack.Domain.Licencas;
using EcoTrack.E2ETests.Infrastructure;

namespace EcoTrack.E2ETests;

[TestClass]
public sealed class CondicionantesApiE2ETests
{
    private static async Task<Guid> CriarLicencaBaseAsync(HttpClient clienteAdmin)
    {
        var sufixo = Guid.NewGuid().ToString("N")[..6];
        var cnpj = Random.Shared.NextInt64(10_000_000_000_000, 99_999_999_999_999).ToString("D14");

        var empResponse = await clienteAdmin.PostAsJsonAsync(
            "/api/empreendimentos",
            new CriarEmpreendimentoRequest(
                RazaoSocial: $"Planta {sufixo} Ltda",
                NomeFantasia: $"Unidade {sufixo}",
                Cnpj: cnpj,
                Municipio: "Lages",
                Uf: "SC",
                Porte: PorteEmpreendimento.Medio,
                StatusLicenciamento: StatusLicenciamento.EmAnalise
            ));
        Assert.AreEqual(HttpStatusCode.Created, empResponse.StatusCode);
        var empreendimentoId = await empResponse.Content.ReadFromJsonAsync<Guid>();

        var hojeUtc = DateTime.UtcNow.Date;
        var tipoValido = Enum.GetValues<TipoLicenca>().FirstOrDefault(v => Convert.ToInt32(v) > 0);

        var licResponse = await clienteAdmin.PostAsJsonAsync(
            "/api/licencas",
            new CriarLicencaRequest(
                EmpreendimentoId: empreendimentoId,
                NumeroProcesso: $"PROC-{sufixo}",
                NumeroLicenca: $"LIC-{sufixo}",
                OrgaoEmissor: "IMA",
                Tipo: tipoValido,
                DataEmissao: hojeUtc.AddDays(-20),
                DataValidade: hojeUtc.AddYears(2)
            ));
        Assert.AreEqual(HttpStatusCode.Created, licResponse.StatusCode);
        return await licResponse.Content.ReadFromJsonAsync<Guid>();
    }

    [TestMethod]
    public async Task Get_sem_token_deve_retornar_401()
    {
        var client = E2ETestFixture.CriarClienteAnonimo();

        var response = await client.GetAsync("/api/condicionantes");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Fluxo_condicionante_evidencia_download_remocao_e_isolamento_entre_tenants()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var adminA = Guid.NewGuid();
        var adminB = Guid.NewGuid();

        var clienteAdminA = E2ETestFixture.CriarClienteAutenticado(tenantA, adminA, nameof(PerfilUsuario.Administrador));
        var clienteAdminB = E2ETestFixture.CriarClienteAutenticado(tenantB, adminB, nameof(PerfilUsuario.Administrador));

        var licencaIdA = await CriarLicencaBaseAsync(clienteAdminA);
        var sufixo = Guid.NewGuid().ToString("N")[..6];
        var periodicidadeValida = Enum.GetValues<PeriodicidadeCondicionante>()
            .FirstOrDefault(v => Convert.ToInt32(v) > 0);

        // 1. Criar condicionante no Tenant A
        var payloadCriacao = new CriarCondicionanteRequest(
            LicencaId: licencaIdA,
            CodigoItem: $"COND-{sufixo}",
            Titulo: $"Monitoramento de Efluentes {sufixo}",
            Descricao: "Monitoramento semestral de efluentes e emissões atmosféricas.",
            Periodicidade: periodicidadeValida,
            DataVencimento: DateTime.UtcNow.Date.AddDays(180),
            ResponsavelTecnico: "Eng. Ambiental Responsável"
        );

        var postCond = await clienteAdminA.PostAsJsonAsync("/api/condicionantes", payloadCriacao);
        var corpoCond = await postCond.Content.ReadAsStringAsync();
        Assert.AreEqual(
            HttpStatusCode.Created,
            postCond.StatusCode,
            $"POST /api/condicionantes retornou {(int)postCond.StatusCode}: {corpoCond}");

        var condicionanteId = await postCond.Content.ReadFromJsonAsync<Guid>();
        Assert.AreNotEqual(Guid.Empty, condicionanteId);

        // 2. Consultar no Tenant A (200) e no Tenant B (404 por isolamento de tenant)
        var getTenantA = await clienteAdminA.GetAsync($"/api/condicionantes/{condicionanteId}");
        var getTenantB = await clienteAdminB.GetAsync($"/api/condicionantes/{condicionanteId}");
        Assert.AreEqual(HttpStatusCode.OK, getTenantA.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, getTenantB.StatusCode);

        // 3. Atualizar condicionante no Tenant A
        var payloadAtualizacao = new AtualizarCondicionanteRequest(
            LicencaId: licencaIdA,
            CodigoItem: payloadCriacao.CodigoItem,
            Titulo: $"Monitoramento Atualizado {sufixo}",
            Descricao: "Monitoramento trimestral de efluentes atualizado.",
            Periodicidade: periodicidadeValida,
            DataVencimento: DateTime.UtcNow.Date.AddDays(90),
            ResponsavelTecnico: "Eng. Ambiental Responsável",
            Status: StatusCondicionante.Pendente
        );

        var putCond = await clienteAdminA.PutAsJsonAsync($"/api/condicionantes/{condicionanteId}", payloadAtualizacao);
        var corpoPut = await putCond.Content.ReadAsStringAsync();
        Assert.AreEqual(
            HttpStatusCode.NoContent,
            putCond.StatusCode,
            $"PUT /api/condicionantes retornou {(int)putCond.StatusCode}: {corpoPut}");

        // 4. Anexar evidência via multipart/form-data com extensão permitida (.pdf)
        var conteudoArquivo = Encoding.UTF8.GetBytes("%PDF-1.4\nRelatorio tecnico de ensaio - EcoTrack E2E\n%%EOF");
        using var multipart = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(conteudoArquivo);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        multipart.Add(fileContent, "Arquivo", $"laudo-{sufixo}.pdf");
        multipart.Add(new StringContent($"ART-{sufixo}"), "NumeroArt");
        multipart.Add(new StringContent("Anexo gerado no teste E2E"), "Observacao");

        var uploadResp = await clienteAdminA.PostAsync(
            $"/api/condicionantes/{condicionanteId}/evidencias",
            multipart);
        var corpoUpload = await uploadResp.Content.ReadAsStringAsync();
        Assert.AreEqual(
            HttpStatusCode.Created,
            uploadResp.StatusCode,
            $"Upload evidência retornou {(int)uploadResp.StatusCode}: {corpoUpload}");

        var evidenciaId = await uploadResp.Content.ReadFromJsonAsync<Guid>();
        Assert.AreNotEqual(Guid.Empty, evidenciaId);

        // 5. Baixar evidência e conferir conteúdo
        var downloadResp = await clienteAdminA.GetAsync(
            $"/api/condicionantes/{condicionanteId}/evidencias/{evidenciaId}/download");
        Assert.AreEqual(HttpStatusCode.OK, downloadResp.StatusCode);
        var bytesBaixados = await downloadResp.Content.ReadAsByteArrayAsync();
        CollectionAssert.AreEqual(conteudoArquivo, bytesBaixados);

        // 6. Remover evidência e excluir condicionante
        var deleteEvidResp = await clienteAdminA.DeleteAsync(
            $"/api/condicionantes/{condicionanteId}/evidencias/{evidenciaId}");
        Assert.IsTrue(
            deleteEvidResp.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent,
            $"Remoção de evidência retornou status inesperado: {deleteEvidResp.StatusCode}");

        var deleteCondResp = await clienteAdminA.DeleteAsync($"/api/condicionantes/{condicionanteId}");
        Assert.IsTrue(
            deleteCondResp.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent,
            $"Exclusão de condicionante retornou status inesperado: {deleteCondResp.StatusCode}");

        var getAposDelete = await clienteAdminA.GetAsync($"/api/condicionantes/{condicionanteId}");
        Assert.AreEqual(HttpStatusCode.NotFound, getAposDelete.StatusCode);
    }
}