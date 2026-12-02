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

public static class UpdatePublisherPaymentDetails
{
    [Authorize(Role = "Admin")]
    public sealed record Command(
        Guid PublisherId,
        string? AccountType,
        string? Method,
        string? BankName,
        string? AccountHolder,
        string? AccountNumber,
        string? SwiftCode,
        string? RoutingNumber,
        string? Currency,
        string? BankAddress
    ) : ICommand<Result>;

    public sealed record UpdatePaymentRequestBody(
        string? AccountType,
        string? Method,
        string? BankName,
        string? AccountHolder,
        string? AccountNumber,
        string? SwiftCode,
        string? RoutingNumber,
        string? Currency,
        string? BankAddress
    );

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.PublisherId).NotEmpty();
            RuleFor(x => x.Method).MaximumLength(100);
            RuleFor(x => x.BankName).MaximumLength(150);
            RuleFor(x => x.AccountHolder).MaximumLength(150);
            RuleFor(x => x.AccountNumber).MaximumLength(100);
            RuleFor(x => x.SwiftCode).MaximumLength(50);
            RuleFor(x => x.RoutingNumber).MaximumLength(50);
            RuleFor(x => x.Currency).MaximumLength(10);
            RuleFor(x => x.BankAddress).MaximumLength(500);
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

            // 1. تحديث نوع الحساب (AccountType) في حالة وجود Enum مطابق
            if (!string.IsNullOrWhiteSpace(request.AccountType) &&
                Enum.TryParse<AccountType>(request.AccountType.Trim(), true, out var parsedAccountType))
            {
                partner.AccountType = parsedAccountType;
            }

            // 2. تحديث بيانات التحويل البنكي
            partner.TransferType = request.Method?.Trim();
            partner.BankName = request.BankName?.Trim();
            partner.AccountHolderName = request.AccountHolder?.Trim();
            partner.SwiftCode = request.SwiftCode?.Trim().ToUpperInvariant();
            partner.RoutingNumber = request.RoutingNumber?.Trim();
            partner.Currency = request.Currency?.Trim().ToUpperInvariant();
            partner.AccountHolderAddress = request.BankAddress?.Trim();

            if (!string.IsNullOrWhiteSpace(request.AccountNumber) && !request.AccountNumber.Contains('*'))
            {
                partner.AccountNumber = request.AccountNumber.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.Method))
            {
                partner.PayoutMethod = PayoutMethod.BankTransfer;
            }

            partner.UpdatedAt = DateTime.UtcNow;

            await dbContext.SaveChangesAsync(cancellationToken);

            return Result.Success();
        }
    }

    public sealed class Endpoint : ICarterModule
    {
        public void AddRoutes(IEndpointRouteBuilder app)
        {
            app.MapPut("/admin/publishers/{id:guid}/payment-details", async (
                Guid id,
                UpdatePaymentRequestBody body,
                ISender sender,
                CancellationToken cancellationToken) =>
            {
                var command = new Command(
                    PublisherId: id,
                    AccountType: body.AccountType,
                    Method: body.Method,
                    BankName: body.BankName,
                    AccountHolder: body.AccountHolder,
                    AccountNumber: body.AccountNumber,
                    SwiftCode: body.SwiftCode,
                    RoutingNumber: body.RoutingNumber,
                    Currency: body.Currency,
                    BankAddress: body.BankAddress
                );

                var result = await sender.Send(command, cancellationToken);

                return result.ToHttpResponse();
            });
        }
    }
}