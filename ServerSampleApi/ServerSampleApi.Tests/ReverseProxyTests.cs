using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ServerSampleApi.Dtos;

namespace ServerSampleApi.Tests;

/// <summary>
/// Test chạy SAU reverse proxy (Caddy): API chỉ thấy IP của Caddy, IP thật của người chơi nằm trong header
/// X-Forwarded-For do Caddy thêm vào. Rate limiter đếm theo IP, nên:
///  - ReverseProxy:Enabled = true (khi chạy sau Caddy): phải tin X-Forwarded-For, mỗi người chơi một bộ đếm riêng.
///    Nếu không, cả thế giới chung MỘT bộ đếm (IP của Caddy): 5 người đăng nhập là người thứ 6 bị chặn.
///  - Không có reverse proxy (mặc định): KHÔNG được tin header đó, vì client tự ghi gì vào cũng được
///    → kẻ dò mật khẩu chỉ cần đổi header mỗi lần là lách được giới hạn.
/// </summary>
public class ReverseProxyTests : IClassFixture<StrictRateLimitApiFactory>
{
    private const string PlayerA = "203.0.113.10";
    private const string PlayerB = "198.51.100.20";

    private readonly StrictRateLimitApiFactory _factory;

    public ReverseProxyTests(StrictRateLimitApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BehindProxy_EachRealClientIpHasItsOwnRateLimit()
    {
        // Server mới (bộ đếm mới), bật chế độ "chạy sau reverse proxy".
        await using WebApplicationFactory<Program> server = _factory.WithWebHostBuilder(builder =>
            builder.UseSetting("ReverseProxy:Enabled", "true"));
        HttpClient client = server.CreateClient();

        // Người chơi A dùng hết lượt rồi bị chặn.
        for (int i = 0; i < StrictRateLimitApiFactory.Limit; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await LoginFromAsync(client, PlayerA)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginFromAsync(client, PlayerA)).StatusCode);

        // Người chơi B (IP khác, cùng đi qua một proxy) KHÔNG bị ảnh hưởng.
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginFromAsync(client, PlayerB)).StatusCode);
    }

    [Fact]
    public async Task WithoutProxy_ForwardedHeaderIsIgnored_SoItCannotBypassRateLimit()
    {
        // Mặc định (không bật ReverseProxy): header do client tự gửi KHÔNG được tin.
        await using WebApplicationFactory<Program> server = _factory.WithWebHostBuilder(_ => { });
        HttpClient client = server.CreateClient();

        for (int i = 0; i < StrictRateLimitApiFactory.Limit; i++)
        {
            await LoginFromAsync(client, PlayerA);
        }

        // Đổi X-Forwarded-For sang "IP khác" vẫn bị chặn: server đếm theo IP THẬT của kết nối, không theo header.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginFromAsync(client, PlayerB)).StatusCode);
    }

    /// <summary>Đăng nhập sai mật khẩu, giả lập request mà reverse proxy chuyển tới thay cho người chơi có IP clientIp.</summary>
    private static Task<HttpResponseMessage> LoginFromAsync(HttpClient client, string clientIp)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/accounts/login")
        {
            Content = JsonContent.Create(new LoginRequest { Username = "victim", Password = "wrong-password" }),
        };
        request.Headers.Add("X-Forwarded-For", clientIp);
        return client.SendAsync(request);
    }
}
