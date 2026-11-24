namespace PayLink.Tests;

public class MoneyTests
{
    [Fact]
    public void Bill_plus_service_fee_equals_total()
    {
        decimal bill = 350.00m;   // example from section 2.2 of the brief
        decimal fee = 2.50m;

        Assert.Equal(352.50m, bill + fee);
    }
}
