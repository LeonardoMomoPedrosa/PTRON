using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using PTRON.Data;
using PTRON.Identity;
using PTRON.Models;
using PTRON.Services;
using Xunit;

namespace PTRON.Tests;

/// <summary>
/// Covers the persistence path used by EquipamentoDialog "Criar cópia":
/// create a new equipamento with the source name/photo/BOM in one shot.
/// </summary>
public sealed class EquipamentoCopyTests : IAsyncLifetime
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<AppDbContext> _options = null!;
    private int _sourceId;
    private int _insumoA;
    private int _insumoB;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        await using var db = new AppDbContext(_options, "leo");
        await db.Database.MigrateAsync();

        var tipo = new TipoInsumo { Nome = "Resistor" };
        db.TiposInsumo.Add(tipo);
        var a = new Insumo { TipoInsumo = tipo, Nome = "10k", Saldo = 10m, CustoUnitario = 1m };
        var b = new Insumo { TipoInsumo = tipo, Nome = "100k", Saldo = 10m, CustoUnitario = 2m };
        db.Insumos.AddRange(a, b);
        var source = new Equipamento
        {
            Nome = "Fonte 12V",
            FotoPath = "/uploads/fonte.jpg",
            Insumos =
            {
                new EquipamentoInsumo { Insumo = a, Qtd = 2m },
                new EquipamentoInsumo { Insumo = b, Qtd = 4m }
            }
        };
        db.Equipamentos.Add(source);
        await db.SaveChangesAsync();

        _sourceId = source.Id;
        _insumoA = a.Id;
        _insumoB = b.Id;
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task Create_with_copied_bom_leaves_the_original_unchanged()
    {
        var service = new EquipamentoService(
            new UserFactory(_options, "leo"),
            new ImageUploadService(new TempHost(), new FixedUser("leo")));

        var source = await service.GetWithBomAsync(_sourceId);
        Assert.NotNull(source);

        var copy = new Equipamento
        {
            Nome = source.Nome + " (cópia)",
            FotoPath = source.FotoPath,
            Insumos = source.Insumos.Select(ei => new EquipamentoInsumo
            {
                InsumoId = ei.InsumoId,
                Qtd = ei.Qtd
            }).ToList()
        };

        await service.CreateAsync(copy);

        Assert.NotEqual(_sourceId, copy.Id);

        var reloaded = await service.GetWithBomAsync(copy.Id);
        Assert.NotNull(reloaded);
        Assert.Equal("Fonte 12V (cópia)", reloaded.Nome);
        Assert.Equal("/uploads/fonte.jpg", reloaded.FotoPath);
        Assert.Equal(2, reloaded.Insumos.Count);
        Assert.Contains(reloaded.Insumos, ei => ei.InsumoId == _insumoA && ei.Qtd == 2m);
        Assert.Contains(reloaded.Insumos, ei => ei.InsumoId == _insumoB && ei.Qtd == 4m);

        var original = await service.GetWithBomAsync(_sourceId);
        Assert.NotNull(original);
        Assert.Equal("Fonte 12V", original.Nome);
        Assert.Equal(2, original.Insumos.Count);
    }

    [Fact]
    public async Task SetInsumoQtd_replaces_the_line_quantity()
    {
        var service = new EquipamentoService(
            new UserFactory(_options, "leo"),
            new ImageUploadService(new TempHost(), new FixedUser("leo")));

        await service.SetInsumoQtdAsync(_sourceId, _insumoA, 7.5m);

        var reloaded = await service.GetWithBomAsync(_sourceId);
        Assert.NotNull(reloaded);
        Assert.Equal(7.5m, Assert.Single(reloaded.Insumos, ei => ei.InsumoId == _insumoA).Qtd);
        Assert.Equal(4m, Assert.Single(reloaded.Insumos, ei => ei.InsumoId == _insumoB).Qtd);
    }

    [Fact]
    public async Task SetInsumoQtd_rejects_zero_or_missing_line()
    {
        var service = new EquipamentoService(
            new UserFactory(_options, "leo"),
            new ImageUploadService(new TempHost(), new FixedUser("leo")));

        var zero = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => service.SetInsumoQtdAsync(_sourceId, _insumoA, 0m));
        Assert.Equal("A quantidade deve ser maior que zero.", zero.Message);

        var missing = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => service.SetInsumoQtdAsync(_sourceId, 999_999, 1m));
        Assert.Equal("Insumo não encontrado na lista do equipamento.", missing.Message);
    }

    private sealed class UserFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;
        private readonly string _userId;

        public UserFactory(DbContextOptions<AppDbContext> options, string userId)
        {
            _options = options;
            _userId = userId;
        }

        public AppDbContext CreateDbContext() => new(_options, _userId);
    }

    private sealed class FixedUser : ICurrentUser
    {
        public FixedUser(string userId) => UserId = userId;
        public string UserId { get; }
    }

    private sealed class TempHost : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "PTRON.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Development";
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
