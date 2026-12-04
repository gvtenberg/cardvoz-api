using System.Security.Cryptography;
using System.Text.Json;
using cardvoz_api.Auth;
using cardvoz_api.DTOs;
using cardvoz_api.DTOs.Cards;
using cardvoz_api.DTOs.Decks;
using cardvoz_api.Models;
using cardvoz_api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cardvoz_api.Tests;

/// <summary>Correções da revisão geral de dez/2026 (docs/tarefas/revisao-geral.md).</summary>
public class RevisaoGeralTests
{
    private static readonly TokenService Tokens = new(new JwtSettings
    {
        SigningKey = RandomNumberGenerator.GetBytes(48),
        Issuer = "cardvoz-api",
        Audience = "cardvoz"
    });

    [Fact]
    public async Task Criar_ficha_com_o_mesmo_id_devolve_a_que_ja_existe()
    {
        using var db = TestDb.Create();
        var ana = TestDb.AddUser(db);
        var bia = TestDb.AddUser(db, "bia@exemplo.com");
        var deck = TestDb.AddDeck(db, ana);
        var deckDaBia = TestDb.AddDeck(db, bia);
        var service = new CardService(db, NullLogger<CardService>.Instance);
        var id = Guid.NewGuid();
        var pedido = new CreateCardDto { Id = id, DeckId = deck.Id, Question = "O que é DNA?", Answer = "Ácido desoxirribonucleico" };

        var (criada, ficha) = await service.CreateAsync(ana.Id, pedido);
        // A resposta se perdeu e a fila do site mandou de novo
        var (repetida, mesma) = await service.CreateAsync(ana.Id, pedido);
        var (deOutra, _) = await service.CreateAsync(bia.Id, new CreateCardDto { Id = id, DeckId = deckDaBia.Id, Question = "p", Answer = "r" });

        Assert.Equal(CreateOutcome.Created, criada);
        Assert.Equal(id, ficha!.Id);
        Assert.Equal(CreateOutcome.Existing, repetida);
        Assert.Equal(id, mesma!.Id);
        Assert.Equal(CreateOutcome.Conflict, deOutra);
        Assert.Single(db.Cards.Where(c => c.DeckId == deck.Id));
        Assert.Empty(db.Cards.Where(c => c.DeckId == deckDaBia.Id));
    }

    [Fact]
    public async Task Criar_ficha_sem_id_continua_funcionando_e_baralho_de_outra_pessoa_nao_existe()
    {
        using var db = TestDb.Create();
        var ana = TestDb.AddUser(db);
        var bia = TestDb.AddUser(db, "bia@exemplo.com");
        var deck = TestDb.AddDeck(db, ana, "primeira");
        var service = new CardService(db, NullLogger<CardService>.Instance);

        var (criada, ficha) = await service.CreateAsync(ana.Id, new CreateCardDto { DeckId = deck.Id, Question = " p ", Answer = " r " });
        var (deOutra, _) = await service.CreateAsync(bia.Id, new CreateCardDto { DeckId = deck.Id, Question = "p", Answer = "r" });

        Assert.Equal(CreateOutcome.Created, criada);
        Assert.Equal("p", ficha!.Question);
        Assert.Equal(2, ficha.DisplayOrder);
        Assert.Equal(CreateOutcome.NotFound, deOutra);
    }

    [Fact]
    public void Texto_recebido_perde_o_caractere_NUL()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        options.Converters.Add(new NoNulStringConverter());

        var dto = JsonSerializer.Deserialize<CreateCardDto>("{\"question\":\"M\\u0000i\\u0000to\",\"answer\":\"ok\",\"voiceNotes\":null}", options)!;

        Assert.Equal("Mito", dto.Question);
        Assert.Equal("ok", dto.Answer);
        Assert.Null(dto.VoiceNotes);
    }

    /// <summary>Servidor de e-mail que falha (fora do ar, bloqueado ou lento demais).</summary>
    private sealed class BrokenSender : EmailSender
    {
        public bool Broken { get; set; } = true;
        public int Sent { get; private set; }
        public BrokenSender() : base(new EmailSettings { Host = "smtp", From = "x@y.com", SiteUrl = "https://cardvoz.test" }) { }
        public override Task SendAsync(string to, string subject, string body)
        {
            if (Broken) throw new OperationCanceledException();
            Sent++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Falha_no_envio_da_confirmacao_nao_bloqueia_o_proximo_pedido()
    {
        using var db = TestDb.Create();
        var user = TestDb.AddUser(db);
        var sender = new BrokenSender();
        var service = new EmailConfirmationService(db, Tokens, sender, NullLogger<EmailConfirmationService>.Instance);

        Assert.Equal(SendConfirmationResult.Failed, await service.SendAsync(user.Id));
        Assert.Empty(db.EmailConfirmationTokens);

        // Antes, este segundo pedido respondia "Já enviamos um link há menos de 1 minuto"
        sender.Broken = false;
        Assert.Equal(SendConfirmationResult.Sent, await service.SendAsync(user.Id));
        Assert.Equal(1, sender.Sent);
    }

    [Fact]
    public async Task Confirmacao_de_email_nao_leva_o_nome_da_conta()
    {
        using var db = TestDb.Create();
        var user = TestDb.AddUser(db);
        user.Name = "Ganhe um prêmio em http://exemplo.test";
        db.SaveChanges();
        var corpo = "";
        var sender = new CapturingSender(body => corpo = body);

        await new EmailConfirmationService(db, Tokens, sender, NullLogger<EmailConfirmationService>.Instance).SendAsync(user.Id);

        Assert.Contains("#codigo=", corpo);
        Assert.DoesNotContain("exemplo.test", corpo);
    }

    private sealed class CapturingSender : EmailSender
    {
        private readonly Action<string> _onBody;
        public CapturingSender(Action<string> onBody) : base(new EmailSettings { Host = "smtp", From = "x@y.com", SiteUrl = "https://cardvoz.test" }) => _onBody = onBody;
        public override Task SendAsync(string to, string subject, string body)
        {
            _onBody(body);
            return Task.CompletedTask;
        }
    }
}
