using Microsoft.EntityFrameworkCore;
using SchedulerService.Api.Models;

namespace SchedulerService.Api.Data;

public class SchedulerDbContext(DbContextOptions<SchedulerDbContext> options) : DbContext(options)
{
    public DbSet<ScheduleEvent> ScheduleEvents => Set<ScheduleEvent>();

    public DbSet<Resource> Resources => Set<Resource>();
}
