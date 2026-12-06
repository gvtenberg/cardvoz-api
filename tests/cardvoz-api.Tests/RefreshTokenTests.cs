using System.Security.Cryptography;
using cardvoz_api.Auth;
using cardvoz_api.Data;
using cardvoz_api.DTOs.Auth;
using cardvoz_api.Models;
using cardvoz_api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cardvoz_api.Tests;

public class RefreshTokenTests
{
    private static readonly TokenService Tokens = new(new JwtSettings
    {
        SigningKey = RandomNumberGenerator.GetBytes(48),
        Issuer = "cardvoz-api",
        Audience = "cardvoz"
    });

    private static AuthService NewAuth(CardVozDbContext db) =>
        new(db, new PasswordHasher<User>(), Tokens, NullLogger<AuthService>.Instance);

    private static async Task<AuthResponseDto> SignUp(AuthService auth) =>
        (await auth.RegisterAsync(new RegisterDto { Name = "Ana", Email = "ana@exemplo.com", Password = "senha-de-teste-123" })).Response!;

    [Fact]
    public async Task Resposta_perdida_na_renovacao_nao_encerra_a_sessao()
    {
        using var db = TestDb.Create();
        var auth = NewAuth(db);
        var session = await SignUp(auth);

        // A página foi recarregada antes de a resposta chegar: a API trocou o token,
        // mas o navegador continua só com o antigo
        Assert.NotNull((await auth.RefreshAsync(session.RefreshToken)).Response);

        var retry = await auth.RefreshAsync(session.RefreshToken);
        Assert.NotNull(retry.Response);
        Assert.NotNull((await auth.RefreshAsync(retry.Response!.RefreshToken)).Response);
    }

    [Fact]
    public async Task Token_antigo_reusado_depois_da_janela_encerra_todas_as_sessoes()
    {
        using var db = TestDb.Create();
        var auth = NewAuth(db);
        var session = await SignUp(auth);
        var current = (await auth.RefreshAsync(session.RefreshToken)).Response!;

        // A troca aconteceu há mais tempo do que a janela de tolerância
        await db.RefreshTokens.Where(t => t.RevokedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow.AddMinutes(-5)));
        db.ChangeTracker.Clear();

        Assert.Null((await auth.RefreshAsync(session.RefreshToken)).Response);
        Assert.Null((await auth.RefreshAsync(current.RefreshToken)).Response);
    }

    [Fact]
    public async Task Token_de_quem_saiu_nao_volta_a_valer()
    {
        using var db = TestDb.Create();
        var auth = NewAuth(db);
        var session = await SignUp(auth);

        await auth.LogoutAsync(session.RefreshToken);
        db.ChangeTracker.Clear();

        Assert.Null((await auth.RefreshAsync(session.RefreshToken)).Response);
    }

    [Fact]
    public async Task Token_antigo_nao_vale_se_a_pessoa_saiu_logo_depois_da_troca()
    {
        using var db = TestDb.Create();
        var auth = NewAuth(db);
        var session = await SignUp(auth);
        var current = (await auth.RefreshAsync(session.RefreshToken)).Response!;

        await auth.LogoutAsync(current.RefreshToken);
        db.ChangeTracker.Clear();

        Assert.Null((await auth.RefreshAsync(session.RefreshToken)).Response);
    }

    [Fact]
    public async Task Token_antigo_nao_vale_se_o_novo_ja_foi_usado()
    {
        using var db = TestDb.Create();
        var auth = NewAuth(db);
        var session = await SignUp(auth);
        var second = (await auth.RefreshAsync(session.RefreshToken)).Response!;
        Assert.NotNull((await auth.RefreshAsync(second.RefreshToken)).Response);

        Assert.Null((await auth.RefreshAsync(session.RefreshToken)).Response);
    }

    [Fact]
    public async Task Token_revogado_por_encerrar_as_sessoes_nao_derruba_a_sessao_nova()
    {
        using var db = TestDb.Create();
        var auth = NewAuth(db);
        var celular = await SignUp(auth);

        // Senha nova (ou suspeita de roubo): todas as sessões são encerradas, há mais
        // tempo do que a janela de tolerância
        await db.RefreshTokens.ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow.AddMinutes(-5)));
        db.ChangeTracker.Clear();
        var computador = (await auth.LoginAsync(new LoginDto { Email = "ana@exemplo.com", Password = "senha-de-teste-123" })).Response!;

        // O celular abre o site com o token antigo: só ele precisa entrar de novo
        Assert.Null((await auth.RefreshAsync(celular.RefreshToken)).Response);
        Assert.NotNull((await auth.RefreshAsync(computador.RefreshToken)).Response);
    }
}
