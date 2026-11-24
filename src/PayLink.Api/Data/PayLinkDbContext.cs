using Microsoft.EntityFrameworkCore;

namespace PayLink.Api.Data;

public class PayLinkDbContext : DbContext
{
    public PayLinkDbContext(DbContextOptions<PayLinkDbContext> options)
        : base(options)
    {
    }
}
