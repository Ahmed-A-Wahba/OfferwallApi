using Carter;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using OfferwallApi.Infrastructure.Authorization;
using OfferwallApi.Infrastructure.Messaging;
using OfferwallApi.Infrastructure.Persistence;
using OfferwallApi.Infrastructure.Results;

namespace OfferwallApi.Features.Admin.Dashboard;

public static class GetDashboardEvents
{
    [Authorize(Role = "Admin")]
    public sealed record Query(
        DateTime? StartDate = null,
        DateTime? EndDate = null,
        int Limit = 10
    ) : IQuery<Result<List<EventResponse>>>;

    public sealed record EventResponse(
        DateTime Time,
        string EventType,
        string Offer,
        Guid UserId,
        string UserDisplayId,
        Guid PublisherId,
        string Publisher,
        decimal PublisherPayout,
        decimal Profit,
        string Status
    );

    internal sealed class Validator : AbstractValidator<Query>
    {
        public Validator()
        {
            RuleFor(x => x.Limit).GreaterThan(0).LessThanOrEqualTo(50);

            RuleFor(x => x.EndDate)
                .GreaterThanOrEqualTo(x => x.StartDate!.Value)
                .When(x => x.StartDate.HasValue && x.EndDate.HasValue)
                .WithMessage("EndDate must be greater than or equal to StartDate.");
        }
    }

    public sealed class Handler(
        ApplicationDbContext dbContext
    ) : IQueryHandler<Query, Result<List<EventResponse>>>
    {
        public async Task<Result<List<EventResponse>>> Handle(Query request, CancellationToken cancellationToken)
        {
            // 1. بناء استعلام التحويلات (Conversions) وتطبيق فلاتر الوقت في SQL Server
            var conversionsQuery = dbContext.Conversions.AsNoTracking();

            if (request.StartDate.HasValue)
                conversionsQuery = conversionsQuery.Where(c => c.CreatedAt >= request.StartDate.Value);

            if (request.EndDate.HasValue)
                conversionsQuery = conversionsQuery.Where(c => c.CreatedAt <= request.EndDate.Value);

            var rawConversions = await conversionsQuery
                .OrderByDescending(c => c.CreatedAt)
                .Take(request.Limit)
                .Select(c => new
                {
                    c.CreatedAt,
                    OfferName = c.OfferCache != null ? c.OfferCache.Name : c.OfferId,
                    c.UserId,
                    PartnerId = c.User != null ? c.User.PartnerId : Guid.Empty,
                    PublisherName = c.User != null && c.User.Partner != null ? c.User.Partner.CompanyName : "UNKNOWN",
                    ShareRatio = c.User != null && c.User.Partner != null ? c.User.Partner.RevenueShareRatio : 1m,
                    c.Payout,
                    Status = c.Type.ToString().ToUpper()
                })
                .ToListAsync(cancellationToken);

            var recentConversions = rawConversions.Select(c =>
            {
                decimal ratio = c.ShareRatio > 0 ? c.ShareRatio : 1m;
                decimal profit = Math.Round((c.Payout / ratio) - c.Payout, 4);

                return new EventResponse(
                    Time: c.CreatedAt,
                    EventType: "CONVERSION",
                    Offer: c.OfferName,
                    UserId: c.UserId,
                    UserDisplayId: FormatUserId(c.UserId),
                    PublisherId: c.PartnerId,
                    Publisher: c.PublisherName,
                    PublisherPayout: c.Payout,
                    Profit: profit,
                    Status: c.Status
                );
            });

            // 2. بناء استعلام النقرات (Clicks) وتطبيق فلاتر الوقت في SQL Server
            var clicksQuery = dbContext.Clicks.AsNoTracking();

            if (request.StartDate.HasValue)
                clicksQuery = clicksQuery.Where(c => c.CreatedAt >= request.StartDate.Value);

            if (request.EndDate.HasValue)
                clicksQuery = clicksQuery.Where(c => c.CreatedAt <= request.EndDate.Value);

            var rawClicks = await clicksQuery
                .OrderByDescending(c => c.CreatedAt)
                .Take(request.Limit)
                .Select(c => new
                {
                    c.CreatedAt,
                    OfferName = c.OfferCache != null ? c.OfferCache.Name : c.OfferId,
                    c.UserId,
                    PartnerId = c.User != null ? c.User.PartnerId : Guid.Empty,
                    PublisherName = c.User != null && c.User.Partner != null ? c.User.Partner.CompanyName : "UNKNOWN"
                })
                .ToListAsync(cancellationToken);

            var recentClicks = rawClicks.Select(c => new EventResponse(
                Time: c.CreatedAt,
                EventType: "CLICK",
                Offer: c.OfferName,
                UserId: c.UserId,
                UserDisplayId: FormatUserId(c.UserId),
                PublisherId: c.PartnerId,
                Publisher: c.PublisherName,
                PublisherPayout: 0.00m,
                Profit: 0.00m,
                Status: "PENDING"
            ));

            // 3. دمج وترتيب الأحداث زمنياً
            var events = recentConversions
                .Concat(recentClicks)
                .OrderByDescending(e => e.Time)
                .Take(request.Limit)
                .ToList();

            return events;
        }

        private static string FormatUserId(Guid userId)
        {
            var str = userId.ToString();
            return $"#USR-{str[..5].ToUpper()}";
        }
    }

    public sealed class Endpoint : ICarterModule
    {
        public void AddRoutes(IEndpointRouteBuilder app)
        {
            app.MapGet(
                "/admin/dashboard/events",
                async ([AsParameters] Query query, ISender sender, CancellationToken cancellationToken) =>
                {
                    var result = await sender.Send(query, cancellationToken);
                    return result.ToHttpResponse();
                });
        }
    }
}