using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Restock.Application.Abstractions;
using Restock.Application.Common;
using Restock.Domain.Entities;

namespace Restock.Application.Companies;

/// <summary>Addresses of the caller's company. Exactly one active address is the default.</summary>
public interface IAddressService
{
    /// <summary>Lists the active addresses, default first.</summary>
    Task<IReadOnlyList<AddressDto>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds an address. The company's first address becomes the default.</summary>
    Task<Result<AddressDto>> CreateAsync(AddressCommand command, CancellationToken ct = default);

    /// <summary>Updates an address.</summary>
    Task<Result<AddressDto>> UpdateAsync(Guid id, AddressCommand command, CancellationToken ct = default);

    /// <summary>Makes an address the default, clearing the previous default.</summary>
    Task<Result<AddressDto>> MakeDefaultAsync(Guid id, CancellationToken ct = default);

    /// <summary>Deactivates an address. Orders keep referencing it.</summary>
    Task<Result> DeleteAsync(Guid id, CancellationToken ct = default);
}

/// <inheritdoc cref="IAddressService"/>
internal sealed class AddressService(
    IApplicationDbContext db,
    ICurrentUser user,
    IValidator<AddressCommand> validator,
    TimeProvider clock) : IAddressService
{
    public async Task<IReadOnlyList<AddressDto>> ListAsync(CancellationToken ct = default) =>
        (await Mine().AsNoTracking().OrderByDescending(a => a.IsDefault).ThenBy(a => a.Label).ToListAsync(ct))
            .Select(ToDto).ToList();

    public async Task<Result<AddressDto>> CreateAsync(AddressCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;

        var address = new Address
        {
            Id = Guid.CreateVersion7(),
            CompanyId = user.CompanyId,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        };
        Apply(address, command);
        // The company's first address becomes the default whether or not it was asked for.
        var makeDefault = command.IsDefault || !await Mine().AnyAsync(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (makeDefault) await ClearDefaultAsync(ct);
        address.IsDefault = makeDefault;
        db.Addresses.Add(address);
        db.Audit(user, clock, "create", "address", address.Id, command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(address);
    }

    public async Task<Result<AddressDto>> UpdateAsync(Guid id, AddressCommand command, CancellationToken ct = default)
    {
        if (await validator.CheckAsync(command, ct) is { } invalid) return invalid;
        var address = await Mine().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (address is null) return AddressErrors.NotFound;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Apply(address, command);
        if (command.IsDefault && !address.IsDefault)
        {
            await ClearDefaultAsync(ct);
            address.IsDefault = true;
        }
        db.Audit(user, clock, "update", "address", address.Id, command);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(address);
    }

    public async Task<Result<AddressDto>> MakeDefaultAsync(Guid id, CancellationToken ct = default)
    {
        var address = await Mine().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (address is null) return AddressErrors.NotFound;
        if (address.IsDefault) return ToDto(address);

        // Two steps in one transaction: ux_addresses_one_default allows only one default at a time.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await ClearDefaultAsync(ct);
        address.IsDefault = true;
        db.Audit(user, clock, "make_default", "address", address.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return ToDto(address);
    }

    /// <summary>Deactivates rather than deletes: past orders still point at this address.</summary>
    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var address = await Mine().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (address is null) return AddressErrors.NotFound;
        address.IsActive = false;
        address.IsDefault = false;
        db.Audit(user, clock, "deactivate", "address", address.Id);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    private IQueryable<Address> Mine() => db.Addresses.Where(a => a.CompanyId == user.CompanyId && a.IsActive);

    private Task<int> ClearDefaultAsync(CancellationToken ct) =>
        Mine().Where(a => a.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDefault, false), ct);

    private static void Apply(Address a, AddressCommand c)
    {
        a.Label = c.Label.Trim();
        a.Line1 = c.Line1.Trim();
        a.Line2 = c.Line2;
        a.City = c.City.Trim();
        a.Region = c.Region;
        a.PostalCode = c.PostalCode;
        a.Latitude = c.Latitude;
        a.Longitude = c.Longitude;
        a.ContactName = c.ContactName;
        a.ContactPhone = c.ContactPhone;
    }

    internal static AddressDto ToDto(Address a) => new(
        a.Id, a.Label, a.Line1, a.Line2, a.City, a.Region, a.PostalCode,
        a.Latitude, a.Longitude, a.ContactName, a.ContactPhone, a.IsDefault);
}
