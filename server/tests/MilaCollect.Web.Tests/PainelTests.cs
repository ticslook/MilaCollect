using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using MilaCollect.Api.Dashboard;
using MilaCollect.Api.Data;
using MilaCollect.Api.Forms;
using MilaCollect.Models;
using MilaCollect.Shared;
using MilaCollect.Services;
using Xunit;

namespace MilaCollect.Web.Tests;

/// <summary>Painel em tempo real: cálculo por tipo de pergunta, condições, filtros, permissões e avisos.</summary>
public class PainelTests
{
    private static readonly TimeZoneInfo Zona = TimeZoneInfo.CreateCustomTimeZone("UTC-4", TimeSpan.FromHours(-4), "UTC-4", "UTC-4");
    private static readonly DateTime Agora = new(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc); // 11:00 no UTC-4

    private static FormDefinition Pesquisa() => new()
    {
        Title = "Teste",
        ShowNumbers = true,
        RecordLocation = true,
        Blocks =
        {
            new FormBlock
            {
                Title = "Perfil",
                Questions =
                {
                    new Question { Id = "termo", Text = "Termo", Type = QuestionType.Consent },
                    new Question
                    {
                        Id = "sexo", Text = "Sexo", Type = QuestionType.SingleChoice, AllowOther = true,
                        Options = { new() { Value = "f", Label = "Feminino" }, new() { Value = "m", Label = "Masculino" } }
                    },
                    new Question
                    {
                        Id = "cult", Text = "Culturas", Type = QuestionType.MultiChoice,
                        Options = { new() { Value = "cacau", Label = "Cacau" }, new() { Value = "cafe", Label = "Café" }, new() { Value = "milho", Label = "Milho" } }
                    },
                    new Question { Id = "idade", Text = "Idade", Type = QuestionType.Number, Unit = "anos" },
                    new Question { Id = "nota", Text = "Nota", Type = QuestionType.Likert, LikertPoints = 5 },
                    new Question { Id = "tem", Text = "Tem filhos?", Type = QuestionType.YesNo },
                    new Question
                    {
                        Id = "filhos", Text = "Quantos filhos?", Type = QuestionType.Number, IsFollowUp = true,
                        DependsOnQuestionId = "tem", DependsOnEquals = "sim"
                    }
                }
            },
            new FormBlock
            {
                Title = "Campo",
                Questions =
                {
                    new Question { Id = "obs", Text = "Observações", Type = QuestionType.Paragraph },
                    new Question { Id = "data", Text = "Data da colheita", Type = QuestionType.Date },
                    new Question { Id = "hora", Text = "Hora", Type = QuestionType.Time },
                    new Question
                    {
                        Id = "grade", Text = "Avalie", Type = QuestionType.ChoiceGrid,
                        Rows = new() { new() { Value = "preco", Label = "Preço" }, new() { Value = "frete", Label = "Frete" } },
                        Options = { new() { Value = "bom", Label = "Bom" }, new() { Value = "ruim", Label = "Ruim" } }
                    },
                    new Question { Id = "gps", Text = "Local", Type = QuestionType.Location },
                    new Question { Id = "foto", Text = "Foto", Type = QuestionType.Photo, MaxPhotos = 3 },
                    new Question { Id = "audio", Text = "Áudio", Type = QuestionType.Audio }
                }
            }
        }
    };

    private static DashboardRow Row(Dictionary<string, string> answers, DateTime? at = null, string device = "Tablet 1",
        string who = "Ana", int version = 1, bool refused = false) =>
        new(Guid.NewGuid(), at ?? Agora.AddHours(-1), device, who, version, refused, answers);

    private static List<DashboardRow> Amostra() => new()
    {
        Row(new()
        {
            ["sexo"] = "f", ["cult"] = "cacau;cafe", ["idade"] = "40", ["nota"] = "5", ["tem"] = "sim", ["filhos"] = "2",
            ["obs"] = "primeira", ["data"] = "2026-12-01", ["hora"] = "08:30", ["grade"] = "preco=bom;frete=ruim",
            ["gps"] = "-11.9|-61.5|4|2026-12-18T10:00:00", ["foto"] = "r1_foto_1.jpg;r1_foto_2.jpg", ["audio"] = "r1_audio.m4a|65",
            ["_loc_entrevista"] = "-11.8|-61.4|5|2026-12-18T10:00:00"
        }, Agora.AddHours(-3)),
        Row(new()
        {
            ["sexo"] = "m", ["cult"] = "cacau", ["idade"] = "51,5", ["nota"] = "3", ["tem"] = "nao",
            ["obs"] = "segunda", ["data"] = "2026-12-03", ["hora"] = "10:15", ["grade"] = "preco=bom",
            ["gps"] = "0|0||"
        }, Agora.AddHours(-2), device: "Celular 1", who: "Beto"),
        Row(new()
        {
            ["sexo"] = "outro", ["sexo_outro"] = "Prefere não dizer", ["cult"] = "milho;cacau", ["idade"] = "29", ["nota"] = "4",
            ["tem"] = "sim", ["filhos"] = "4"
        }, Agora.AddDays(-2), device: "link", who: "(respondeu pelo link)"),
        Row(new() { ["termo"] = "nao" }, Agora.AddHours(-1), refused: true)
    };

    private static DashboardData Montar(List<DashboardRow>? rows = null, DashboardFilter? filtro = null, ISet<string>? enviados = null,
        Dictionary<int, HashSet<string>>? versoes = null) =>
        DashboardBuilder.Build(Pesquisa(), versoes, rows ?? Amostra(), filtro ?? new(), Zona, Agora, enviados);

    private static DashboardCard Cartao(DashboardData d, string id) =>
        d.Blocks.SelectMany(b => b.Cards).Single(c => c.Question.Id == id);

    [Fact]
    public void Topo_conta_finalizadas_hoje_recusas_aparelhos_e_dias()
    {
        var d = Montar();
        Assert.Equal(3, d.Total);
        Assert.Equal(1, d.Refused);
        Assert.Equal(2, d.Today);
        Assert.Equal(new[] { "Celular 1", "Tablet 1", "link" }.OrderBy(x => x), d.ByDevice.Select(b => b.Label).OrderBy(x => x));
        Assert.Equal(3, d.PerDay.Count); // 16/12, 17/12 (zero) e 18/12
        Assert.Equal(new[] { 1, 0, 2 }, d.PerDay.Select(b => b.Count));
        Assert.Equal(new[] { "Celular 1", "Tablet 1", "link" }.OrderBy(x => x), d.Devices.OrderBy(x => x));
    }

    [Fact]
    public void Termo_nao_vira_cartao_e_numeracao_e_a_do_app()
    {
        var d = Montar();
        Assert.DoesNotContain(d.Blocks.SelectMany(b => b.Cards), c => c.Question.Type == QuestionType.Consent);
        // Mesma numeração do app: o termo também conta; o subitem não.
        Assert.Equal("2. Sexo", Cartao(d, "sexo").Title);
        Assert.Equal("Quantos filhos?", Cartao(d, "filhos").Title);
        Assert.Equal(new[] { "Perfil", "Campo" }, d.Blocks.Select(b => b.Title));
    }

    [Fact]
    public void Escolha_unica_com_outro_conta_e_lista_textos()
    {
        var c = Cartao(Montar(), "sexo");
        Assert.Equal(DashboardCardKind.Choice, c.Kind);
        Assert.Equal(3, c.Answered);
        Assert.Equal(new[] { ("Feminino", 1), ("Masculino", 1), ("Outro", 1) }, c.Bars.Select(b => (b.Label, b.Count)));
        Assert.Equal(33.3, c.Bars[0].Percent);
        Assert.Equal(1, c.OtherCount);
        Assert.Equal("Prefere não dizer", c.OtherTexts.Single().Text);
    }

    [Fact]
    public void Multipla_escolha_usa_porcentagem_de_quem_respondeu()
    {
        var c = Cartao(Montar(), "cult");
        Assert.Equal(DashboardCardKind.Multi, c.Kind);
        var cacau = c.Bars.Single(b => b.Label == "Cacau");
        Assert.Equal(3, cacau.Count);
        Assert.Equal(100, cacau.Percent);
        Assert.Equal(33.3, c.Bars.Single(b => b.Label == "Milho").Percent);
    }

    [Fact]
    public void Numero_tem_media_mediana_minimo_maximo_e_histograma()
    {
        var c = Cartao(Montar(), "idade");
        Assert.Equal(DashboardCardKind.Numeric, c.Kind);
        Assert.Equal(3, c.Answered);
        Assert.Equal(40.1666, c.Mean!.Value, 3);
        Assert.Equal(40, c.Median);
        Assert.Equal(29, c.Min);
        Assert.Equal(51.5, c.Max);
        Assert.Equal("anos", c.Unit);
        Assert.Equal(3, c.Bars.Sum(b => b.Count));
    }

    [Fact]
    public void Mediana_com_quantidade_par_e_media_dos_dois_do_meio()
    {
        var rows = new List<DashboardRow> { Row(new() { ["idade"] = "10" }), Row(new() { ["idade"] = "20" }) };
        Assert.Equal(15, Cartao(Montar(rows), "idade").Median);
    }

    [Fact]
    public void Escala_tem_uma_barra_por_ponto()
    {
        var c = Cartao(Montar(), "nota");
        Assert.Equal(5, c.Bars.Count);
        Assert.Equal(new[] { 0, 0, 1, 1, 1 }, c.Bars.Select(b => b.Count));
        Assert.Equal(4, c.Mean);
    }

    [Fact]
    public void Pergunta_condicional_conta_so_quem_viu()
    {
        var d = Montar();
        var filhos = Cartao(d, "filhos");
        Assert.Equal(2, filhos.Shown);   // só quem disse "sim"
        Assert.Equal(2, filhos.Answered);
        Assert.Equal(3, Cartao(d, "tem").Shown);
    }

    [Fact]
    public void Pergunta_que_nao_existia_na_versao_da_resposta_nao_entra_no_denominador()
    {
        var rows = new List<DashboardRow>
        {
            Row(new() { ["sexo"] = "f" }, version: 1),
            Row(new() { ["sexo"] = "m", ["obs"] = "nova" }, version: 2)
        };
        var versoes = new Dictionary<int, HashSet<string>>
        {
            [1] = new() { "sexo" },
            [2] = Pesquisa().AllQuestions().Select(q => q.Id).ToHashSet()
        };
        var d = Montar(rows, versoes: versoes);
        Assert.Equal(1, Cartao(d, "obs").Shown);
        Assert.Equal(2, Cartao(d, "sexo").Shown);
    }

    [Fact]
    public void Texto_mostra_as_mais_recentes_primeiro_ate_dez()
    {
        var rows = Enumerable.Range(1, 12).Select(i => Row(new() { ["obs"] = $"t{i}" }, Agora.AddMinutes(-100 + i))).ToList();
        var c = Cartao(Montar(rows), "obs");
        Assert.Equal(12, c.Answered);
        Assert.Equal(10, c.Latest.Count);
        Assert.Equal("t12", c.Latest[0].Text);
    }

    [Fact]
    public void Data_e_hora_viram_linha_do_tempo()
    {
        var d = Montar();
        var data = Cartao(d, "data");
        Assert.Equal(DashboardCardKind.Timeline, data.Kind);
        Assert.Equal(3, data.Bars.Count); // 01, 02 e 03/12
        Assert.Equal(new[] { 1, 0, 1 }, data.Bars.Select(b => b.Count));
        var hora = Cartao(d, "hora");
        Assert.Equal(new[] { "08h", "09h", "10h" }, hora.Bars.Select(b => b.Label));
    }

    [Fact]
    public void Datas_distantes_sao_agrupadas_por_mes()
    {
        var bars = DashboardBuilder.DateBuckets(new() { new(2026, 1, 5), new(2026, 3, 9), new(2026, 3, 20) }, out var mensal);
        Assert.True(mensal);
        Assert.Equal(new[] { ("01/2026", 1), ("02/2026", 0), ("03/2026", 2) }, bars.Select(b => (b.Label, b.Count)));
    }

    [Fact]
    public void Grade_conta_por_linha_e_coluna()
    {
        var c = Cartao(Montar(), "grade");
        Assert.Equal(2, c.Answered);
        var preco = c.GridRows.Single(r => r.Label == "Preço");
        Assert.Equal(2, preco.Answered);
        Assert.Equal(100, preco.Cells.Single(x => x.Label == "Bom").Percent);
        Assert.Equal(1, c.GridRows.Single(r => r.Label == "Frete").Answered);
    }

    [Fact]
    public void Gps_ignora_coordenada_zerada_e_mostra_local_da_entrevista()
    {
        var d = Montar();
        var gps = Cartao(d, "gps");
        Assert.Single(gps.Points);
        Assert.Equal(-11.9, gps.Points[0].Latitude);
        Assert.NotNull(d.InterviewLocations);
        Assert.Single(d.InterviewLocations!.Points);
    }

    [Fact]
    public void Foto_e_audio_mostram_so_arquivos_ja_enviados()
    {
        var rows = Amostra();
        var uid = rows[0].Uid;
        var d = Montar(rows, enviados: new HashSet<string> { $"{uid}/r1_foto_2.jpg" });
        var foto = Cartao(d, "foto");
        Assert.Equal(1, foto.Answered);
        Assert.Equal(2, foto.MediaTotal);
        Assert.Equal("r1_foto_2.jpg", foto.Media.Single().File);
        var audio = Cartao(d, "audio");
        Assert.Equal(65, audio.MediaTotal);
        Assert.Empty(audio.Media); // ainda não subiu
    }

    [Fact]
    public void Lista_grande_mostra_as_mais_escolhidas_e_soma_o_resto()
    {
        var def = new FormDefinition
        {
            Blocks =
            {
                new FormBlock
                {
                    Questions =
                    {
                        new Question
                        {
                            Id = "mun", Text = "Município", Type = QuestionType.Dropdown,
                            Options = Enumerable.Range(1, 40).Select(i => new QuestionOption { Value = $"m{i}", Label = $"Município {i}" }).ToList()
                        }
                    }
                }
            }
        };
        var rows = Enumerable.Range(1, 20).Select(i => Row(new() { ["mun"] = $"m{i}" }))
            .Concat(Enumerable.Range(0, 5).Select(_ => Row(new() { ["mun"] = "m3" }))).ToList();
        var c = DashboardBuilder.Build(def, null, rows, new(), Zona, Agora).Blocks[0].Cards[0];
        Assert.Equal(DashboardBuilder.TopBars, c.Bars.Count);
        Assert.Equal("Município 3", c.Bars[0].Label);
        Assert.Equal(6, c.Bars[0].Count);
        Assert.NotNull(c.Remaining);
        Assert.Equal(25, c.Bars.Sum(b => b.Count) + c.Remaining!.Count);
    }

    [Fact]
    public void Filtros_por_aparelho_versao_e_periodo()
    {
        Assert.Equal(1, Montar(filtro: new(Device: "Celular 1")).Total);
        Assert.Equal(0, Montar(filtro: new(Version: 2)).Total);
        // 16/12 no fuso da pesquisa: só a resposta de dois dias atrás.
        var d = Montar(filtro: new(From: new DateOnly(2026, 12, 16), To: new DateOnly(2026, 12, 16)));
        Assert.Equal(1, d.Total);
        Assert.Equal("link", d.ByDevice.Single().Label);
        // As opções do filtro continuam completas.
        Assert.Equal(3, d.Devices.Count);
    }

    [Fact]
    public void Resposta_de_madrugada_cai_no_dia_do_fuso_da_pesquisa()
    {
        // 02:00 UTC de 18/12 = 22:00 de 17/12 no UTC-4.
        var rows = new List<DashboardRow> { Row(new() { ["sexo"] = "f" }, new DateTime(2026, 12, 18, 2, 0, 0, DateTimeKind.Utc)) };
        Assert.Equal(1, Montar(rows, new(From: new DateOnly(2026, 12, 17), To: new DateOnly(2026, 12, 17))).Total);
        Assert.Equal(0, Montar(rows).Today);
    }

    [Fact]
    public void Histograma_de_valores_quebrados_tem_ate_oito_faixas()
    {
        var bars = DashboardBuilder.Histogram(Enumerable.Range(0, 50).Select(i => i * 1.7).ToList());
        Assert.Equal(8, bars.Count);
        Assert.Equal(50, bars.Sum(b => b.Count));
    }

    // ---------- Avisos ao vivo ----------

    [Fact]
    public void Aviso_chega_so_para_quem_assina_a_pesquisa_e_para_depois_de_descartar()
    {
        var notifier = new DashboardNotifier();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        int chamadas = 0;
        var sub = notifier.Subscribe(a, () => chamadas++);
        notifier.Notify(b);
        notifier.Notify(a);
        Assert.Equal(1, chamadas);
        sub.Dispose();
        sub.Dispose();
        notifier.Notify(a);
        Assert.Equal(1, chamadas);
        Assert.Equal(0, notifier.Count(a));
    }

    [Fact]
    public void Painel_com_erro_nao_impede_aviso_aos_outros()
    {
        var notifier = new DashboardNotifier();
        var id = Guid.NewGuid();
        int ok = 0;
        using var s1 = notifier.Subscribe(id, () => throw new InvalidOperationException());
        using var s2 = notifier.Subscribe(id, () => ok++);
        notifier.Notify(id);
        Assert.Equal(1, ok);
    }

    // ---------- Permissões (serviço com banco em memória) ----------

    private static (AppDbContext Db, Guid Form, Dictionary<FormRole, Guid> Users, Guid Outsider) Banco(bool publicada = true)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var users = new Dictionary<FormRole, Guid>();
        var form = new Form { Title = "UNIR", Code = "ABCD-EF", ClientFormId = "x" };
        foreach (var role in new[] { FormRole.Owner, FormRole.Editor, FormRole.Interviewer })
        {
            var u = new User { GoogleSubject = role.ToString(), Email = $"{role}@exemplo.com", Name = role.ToString() };
            db.Users.Add(u);
            users[role] = u.Id;
            db.FormMembers.Add(new FormMember { FormId = form.Id, UserId = u.Id, Role = role });
        }
        form.OwnerId = users[FormRole.Owner];
        var outsider = new User { GoogleSubject = "fora", Email = "fora@exemplo.com", Name = "Fora" };
        db.Users.Add(outsider);
        db.Forms.Add(form);
        if (publicada)
            db.FormVersions.Add(new FormVersion { FormId = form.Id, Version = 1, DefinitionJson = FormFileCodec.Serialize(Pesquisa()) });
        db.Responses.Add(new Response
        {
            ResponseUid = Guid.NewGuid(), FormId = form.Id, FormVersion = 1, RespondentName = "Ana", DeviceName = "Tablet 1",
            AnswersJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["sexo"] = "f" }),
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        });
        db.SaveChanges();
        return (db, form.Id, users, outsider.Id);
    }

    [Theory]
    [InlineData(FormRole.Owner)]
    [InlineData(FormRole.Editor)]
    public async Task Dono_e_editor_veem_o_painel(FormRole papel)
    {
        var (db, form, users, _) = Banco();
        var view = await new DashboardService(new FormService(db)).LoadAsync(form, users[papel], new());
        Assert.Equal(1, view.Data.Total);
        Assert.Equal(1, Cartao(view.Data, "sexo").Bars.Single(b => b.Label == "Feminino").Count);
    }

    [Fact]
    public async Task Entrevistador_recebe_403()
    {
        var (db, form, users, _) = Banco();
        var ex = await Assert.ThrowsAsync<FormException>(() => new DashboardService(new FormService(db)).LoadAsync(form, users[FormRole.Interviewer], new()));
        Assert.Equal(403, ex.Status);
    }

    [Fact]
    public async Task Quem_nao_participa_recebe_403()
    {
        var (db, form, _, fora) = Banco();
        var ex = await Assert.ThrowsAsync<FormException>(() => new DashboardService(new FormService(db)).LoadAsync(form, fora, new()));
        Assert.Equal(403, ex.Status);
    }

    [Fact]
    public async Task Pesquisa_nao_publicada_nao_tem_painel()
    {
        var (db, form, users, _) = Banco(publicada: false);
        var ex = await Assert.ThrowsAsync<FormException>(() => new DashboardService(new FormService(db)).LoadAsync(form, users[FormRole.Owner], new()));
        Assert.Equal(404, ex.Status);
    }

    private sealed class Site : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Database:MigrateOnStartup", "false");
            builder.UseSetting("Jwt:SigningKey", new string('k', 40));
        }
    }

    [Fact]
    public async Task Visitante_sem_login_vai_para_a_pagina_de_entrar()
    {
        using var site = new Site();
        using var client = site.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var response = await client.GetAsync($"/pesquisas/{Guid.NewGuid()}/painel");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/entrar", response.Headers.Location!.PathAndQuery);
    }
}
