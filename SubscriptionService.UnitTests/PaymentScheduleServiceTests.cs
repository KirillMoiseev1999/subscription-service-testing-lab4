using NUnit.Framework;
using SubscriptionService.Models;
using SubscriptionService.Services;

namespace SubscriptionService.UnitTests;

public class PaymentScheduleServiceTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);
    private readonly PaymentScheduleService service = new();

    [TestCase(-1)]
    [TestCase(366)]
    public void InvalidDayCountIsRejected(int days)
    {
        Assert.That(() => service.GetUpcomingPayments([], Today, days),
            Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [TestCase(0)]
    [TestCase(365)]
    public void IncludesBothBoundariesAndSortsByDateThenName(int days)
    {
        var first = new Subscription { ServiceName = "Alpha", NextPaymentDate = Today };
        var second = new Subscription { ServiceName = "Beta", NextPaymentDate = Today };
        var end = new Subscription { ServiceName = "Zulu", NextPaymentDate = Today.AddDays(days) };
        Subscription[] subscriptions =
        [
            end,
            second,
            new() { NextPaymentDate = Today.AddDays(-1) },
            new() { NextPaymentDate = Today.AddDays(days + 1) },
            new() { NextPaymentDate = Today, IsActive = false },
            first
        ];

        Assert.That(service.GetUpcomingPayments(subscriptions, Today, days),
            Is.EqualTo(new[] { first, second, end }));
    }

    [Test]
    public void EmptyListHasNoUpcomingPayments()
    {
        Assert.That(service.GetUpcomingPayments([], Today, 30), Is.Empty);
    }
}
