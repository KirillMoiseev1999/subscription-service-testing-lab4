using NUnit.Framework;
using SubscriptionService.Models;
using SubscriptionService.Services;

namespace SubscriptionService.UnitTests;

public class AnalyticsServiceTests
{
    private readonly AnalyticsService service = new();

    [Test]
    public void EmptyListHasNoExpenses()
    {
        Assert.That(service.CalculateMonthlyExpenses([]), Is.Zero);
        Assert.That(service.CalculateYearlyExpenses([]), Is.Zero);
    }

    [Test]
    public void TotalsIncludeOnlyActiveSubscriptions()
    {
        Subscription[] subscriptions =
        [
            new() { Price = 300m, BillingPeriod = "monthly" },
            new() { Price = 1200m, BillingPeriod = "yearly" },
            new() { Price = 900m, BillingPeriod = "monthly", IsActive = false }
        ];

        Assert.That(service.CalculateMonthlyExpenses(subscriptions), Is.EqualTo(400m));
        Assert.That(service.CalculateYearlyExpenses(subscriptions), Is.EqualTo(4800m));
    }

    [Test]
    public void MonthlyTotalRoundsAfterSummingAnnualCosts()
    {
        Subscription[] subscriptions =
        [
            new() { Price = 0.03m, BillingPeriod = "yearly" },
            new() { Price = 0.03m, BillingPeriod = "yearly" }
        ];

        Assert.That(service.CalculateMonthlyExpenses(subscriptions), Is.EqualTo(0.01m));
        Assert.That(service.CalculateYearlyExpenses(subscriptions), Is.EqualTo(0.06m));
    }

    [Test]
    public void UnknownBillingPeriodIsIgnored()
    {
        Subscription[] subscriptions = [new() { Price = 100m, BillingPeriod = "weekly" }];

        Assert.That(service.CalculateMonthlyExpenses(subscriptions), Is.Zero);
        Assert.That(service.CalculateYearlyExpenses(subscriptions), Is.Zero);
    }
}
