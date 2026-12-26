using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenRestoApi.Core.Domain;
using OpenRestoApi.Infrastructure.Persistence;

namespace OpenRestoApi.Tests.Integration;

/// <summary>
/// The Staff role boundary through the real pipeline: Staff can work bookings, but the
/// Manager-level settings (Email &amp; Push, brand, native app, location information) stay closed.
/// </summary>
public class StaffRoleTests(TestWebAppFactory factory) : IClassFixture<TestWebAppFactory>
{
    private readonly TestWebAppFactory _factory = factory;

    private async Task<HttpClient> ClientForRoleAsync(string email, string role)
    {
        AdminCredential account;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            account = await db.AdminCredentials.FirstOrDefaultAsync(c => c.Email == email)
                ?? db.AdminCredentials.Add(new AdminCredential
                {
                    Email = email,
                    PasswordHash = "unused",
                    PasswordSalt = "unused",
                    Role = role,
                    IsActive = true,
                }).Entity;
            await db.SaveChangesAsync();
        }

        return _factory.CreateClientWithToken(
            TestWebAppFactory.GenerateJwt(account.Id, account.Email, account.Role));
    }

    private (int restaurantId, int sectionId, int tableId) GetSeededIds()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Restaurant restaurant = db.Restaurants.First();
        Section section = db.Sections.First(s => s.RestaurantId == restaurant.Id);
        Table table = db.Tables.First(t => t.SectionId == section.Id);
        return (restaurant.Id, section.Id, table.Id);
    }

    [Fact]
    public async Task Staff_CanViewAndCancelBooking()
    {
        HttpClient owner = _factory.CreateAuthenticatedClient();
        (int restaurantId, int sectionId, int tableId) = GetSeededIds();

        HttpResponseMessage createResponse = await owner.PostAsJsonAsync("/api/admin/bookings", new
        {
            restaurantId,
            sectionId,
            tableId,
            date = DateTime.UtcNow.AddDays(200).ToString("yyyy-MM-ddT12:00:00"),
            customerEmail = "staff-booking@test.com",
            seats = 2,
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        JsonElement created = await createResponse.Content.ReadFromJsonAsync<JsonElement>();
        int bookingId = created.GetProperty("id").GetInt32();

        HttpClient staff = await ClientForRoleAsync("staff-booking@test.com", UserRoles.Staff);

        HttpResponseMessage viewResponse = await staff.GetAsync($"/api/admin/bookings/{bookingId}");
        Assert.Equal(HttpStatusCode.OK, viewResponse.StatusCode);

        HttpResponseMessage cancelResponse = await staff.PostAsync(
            $"/api/admin/bookings/{bookingId}/cancel", null);
        Assert.Equal(HttpStatusCode.NoContent, cancelResponse.StatusCode);
    }

    [Fact]
    public async Task Staff_CannotChangeEmailAndPushSettings()
    {
        HttpClient staff = await ClientForRoleAsync("staff-settings@test.com", UserRoles.Staff);
        HttpResponseMessage staffResponse = await staff.PatchAsJsonAsync(
            "/api/admin/email-settings", new
            {
                host = "staff-smtp.example.com",
                port = 587,
                fromEmail = "staff@example.com",
            });
        Assert.Equal(HttpStatusCode.Forbidden, staffResponse.StatusCode);

        // Managers keep the access Staff was denied, so the new policy did not tighten them.
        HttpClient manager = await ClientForRoleAsync("manager-settings@test.com", UserRoles.Manager);
        HttpResponseMessage managerResponse = await manager.PatchAsJsonAsync(
            "/api/admin/email-settings", new
            {
                host = "manager-smtp.example.com",
                port = 587,
                fromEmail = "manager@example.com",
            });
        Assert.Equal(HttpStatusCode.OK, managerResponse.StatusCode);
    }
}
