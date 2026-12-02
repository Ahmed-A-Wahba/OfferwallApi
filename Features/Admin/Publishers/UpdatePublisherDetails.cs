using Carter;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using OfferwallApi.Infrastructure.Authorization;
using OfferwallApi.Infrastructure.Messaging;
using OfferwallApi.Infrastructure.Persistence;
using OfferwallApi.Infrastructure.Results;
using OfferwallApi.Shared.Entities;

namespace OfferwallApi.Features.Admin.Publishers;

public static class UpdatePublisherDetails
{
    [Authorize(Role = "Admin")]
    public sealed record Command(
        Guid PublisherId,
        string Email,
        CompanyDetailsRequest Company,
        ContactPersonRequest Contact
    ) : ICommand<Result>;

    public sealed record CompanyDetailsRequest(
        string LegalName,
        string TradingName,
        string? RegistrationNumber,
        string? TaxId,
        string? Country,
        string? Address
    );

    public sealed record ContactPersonRequest(
        string Name,
        string Email,
        string? Phone
    );

    public sealed record UpdateRequestBody(
        string Email,
        CompanyDetailsRequest Company,
        ContactPersonRequest Contact
    );

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.PublisherId).NotEmpty();
            RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(200);

            RuleFor(x => x.Company).NotNull();
            RuleFor(x => x.Company.LegalName).NotEmpty().MaximumLength(200);
            RuleFor(x => x.Company.TradingName).NotEmpty().MaximumLength(200);
            RuleFor(x => x.Company.RegistrationNumber).MaximumLength(100);
            RuleFor(x => x.Company.TaxId).MaximumLength(100);
            RuleFor(x => x.Company.Address).MaximumLength(500);

            RuleFor(x => x.Contact).NotNull();
            RuleFor(x => x.Contact.Name).NotEmpty().MaximumLength(150);
            RuleFor(x => x.Contact.Email).NotEmpty().EmailAddress().MaximumLength(200);
            RuleFor(x => x.Contact.Phone).MaximumLength(50);
        }
    }

    internal sealed class Handler(ApplicationDbContext dbContext)
        : ICommandHandler<Command, Result>
    {
        public async Task<Result> Handle(Command request, CancellationToken cancellationToken)
        {
            var partner = await dbContext.Partners
                .FirstOrDefaultAsync(p => p.PartnerId == request.PublisherId, cancellationToken);

            if (partner is null)
                return Error.NotFound("Publisher.NotFound", "The requested publisher was not found.");

            var normalizedEmail = request.Email.Trim();

            // التأكد من عدم استخدام الإيميل الرئيسي لدى شريك آخر
            bool emailExists = await dbContext.Partners
                .AnyAsync(p => p.PartnerId != request.PublisherId && p.Email == normalizedEmail, cancellationToken);

            if (emailExists)
                return Error.Conflict("Publisher.EmailConflict", "This email is already associated with another publisher.");

            // 1. تحديث الإيميل الرئيسي وبيانات الشركة
            partner.Email = normalizedEmail;
            partner.LegalName = request.Company.LegalName.Trim();
            partner.TradingName = request.Company.TradingName.Trim();
            partner.CompanyName = request.Company.TradingName.Trim();
            partner.RegistrationNumber = request.Company.RegistrationNumber?.Trim();
            partner.TaxRegistrationNumber = request.Company.TaxId?.Trim();
            partner.RegisteredAddress = request.Company.Address?.Trim();

            if (!string.IsNullOrWhiteSpace(request.Company.Country) &&
                Enum.TryParse<Country>(request.Company.Country.Trim(), true, out var parsedCountry))
            {
                partner.CountryCode = parsedCountry;
            }

            // 2. تحديث بيانات الشخص المسؤول (Contact Person)
            partner.ContactFullName = request.Contact.Name.Trim();
            partner.FullName = request.Contact.Name.Trim();

            partner.ContactEmail = request.Contact.Email.Trim();

            partner.ContactPhoneNumber = request.Contact.Phone?.Trim();
            partner.PhoneNumber = request.Contact.Phone?.Trim();

            partner.UpdatedAt = DateTime.UtcNow;

            await dbContext.SaveChangesAsync(cancellationToken);

            return Result.Success();
        }
    }

    public sealed class Endpoint : ICarterModule
    {
        public void AddRoutes(IEndpointRouteBuilder app)
        {
            app.MapPut("/admin/publishers/{id:guid}", async (
                Guid id,
                UpdateRequestBody body,
                ISender sender,
                CancellationToken cancellationToken) =>
            {
                var command = new Command(id, body.Email, body.Company, body.Contact);
                var result = await sender.Send(command, cancellationToken);

                return result.ToHttpResponse();
            });
        }
    }
}