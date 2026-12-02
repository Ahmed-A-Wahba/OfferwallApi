using Carter;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfferwallApi.Infrastructure.Authorization;
using OfferwallApi.Infrastructure.Interfaces;
using OfferwallApi.Infrastructure.Messaging;
using OfferwallApi.Infrastructure.Persistence;
using OfferwallApi.Infrastructure.Results;
using OfferwallApi.Shared.Entities;

namespace OfferwallApi.Features.Admin.Payouts;

public static class MarkPayoutAsPaid
{
    [Authorize(Role = "Admin")]
    public sealed record Command(
        Guid PayoutId,
        decimal? PaidAmount,
        IFormFile? ProofFile,
        string? Notes
    ) : ICommand<Result<Response>>;

    public sealed record Response(
        Guid PayoutId,
        decimal Amount,
        decimal PaidAmount,
        string? ProofUrl,
        DateTime PaidAt
    );

    public sealed class FormRequest
    {
        public decimal? PaidAmount { get; set; }
        public IFormFile? ProofFile { get; set; }
        public string? Notes { get; set; }
    }

    internal sealed class Validator : AbstractValidator<Command>
    {
        private static readonly string[] AllowedExtensions = [".jpg", ".jpeg", ".png", ".webp", ".pdf"];
        private const long MaxFileSizeInBytes = 5 * 1024 * 1024; // 5 MB

        public Validator()
        {
            RuleFor(x => x.PayoutId).NotEmpty();

            RuleFor(x => x.PaidAmount)
                .GreaterThan(0)
                .When(x => x.PaidAmount.HasValue)
                .WithMessage("Paid amount must be greater than zero.");

            RuleFor(x => x.ProofFile)
                .Must(file => file!.Length > 0 && file.Length <= MaxFileSizeInBytes)
                .When(x => x.ProofFile is not null)
                .WithMessage("Proof file must not be empty and must not exceed 5 MB.")
                .Must(file =>
                {
                    var ext = Path.GetExtension(file!.FileName).ToLowerInvariant();
                    return AllowedExtensions.Contains(ext);
                })
                .When(x => x.ProofFile is not null)
                .WithMessage("Only JPG, PNG, WEBP, and PDF files are allowed.");

            RuleFor(x => x.Notes).MaximumLength(500);
        }
    }

    internal sealed class Handler(
    ApplicationDbContext dbContext,
    IStorageService storageService)
    : ICommandHandler<Command, Result>
    {
        public async Task<Result> Handle(Command request, CancellationToken cancellationToken)
        {
            var payout = await dbContext.Payouts
                .FirstOrDefaultAsync(p => p.PayoutId == request.PayoutId, cancellationToken);

            if (payout is null)
                return Error.NotFound("Payout.NotFound", "The requested payout record was not found.");

            if (payout.Status != PayoutStatus.Pending)
                return Error.Validation(
                    "Payout.InvalidStatus",
                    $"Cannot mark payout as paid because its current status is '{payout.Status}'.");

            payout.Status = PayoutStatus.Paid;
            payout.PaidAt = DateTime.UtcNow;
            payout.PaidAmount = request.PaidAmount ?? payout.Amount;

            if (!string.IsNullOrWhiteSpace(request.Notes))
                payout.Notes = request.Notes.Trim();

            await dbContext.SaveChangesAsync(cancellationToken);

            if (request.ProofFile is not null)
            {
                payout.ProofUrl = await storageService.SaveFileAsync(
                    request.ProofFile,
                    "payout-proofs",
                    cancellationToken);

                await dbContext.SaveChangesAsync(cancellationToken);
            }

            return Result.Success();
        }
    }


    public sealed class Endpoint : ICarterModule
    {
        public void AddRoutes(IEndpointRouteBuilder app)
        {
            app.MapPatch("/admin/payouts/{id:guid}/pay", async (
                Guid id,
                [FromForm] FormRequest form,
                ISender sender,
                CancellationToken cancellationToken) =>
            {
                var command = new Command(
                    PayoutId: id,
                    PaidAmount: form.PaidAmount,
                    ProofFile: form.ProofFile,
                    Notes: form.Notes
                );

                var result = await sender.Send(command, cancellationToken);
                return result.ToHttpResponse();
            })
            .DisableAntiforgery(); // ضروري في Minimal APIs عند استقبال [FromForm] / IFormFile
        }
    }
}