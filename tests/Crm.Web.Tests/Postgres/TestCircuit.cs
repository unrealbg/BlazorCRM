namespace Crm.Web.Tests.Postgres
{
    using System.Reflection;
    using System.Security.Claims;
    using Crm.Web.Infrastructure;
    using Microsoft.AspNetCore.Authentication.Cookies;
    using Microsoft.AspNetCore.Components;
    using Microsoft.AspNetCore.Components.Authorization;
    using Microsoft.AspNetCore.Components.Server.Circuits;
    using Microsoft.AspNetCore.Components.Web;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;
    using Microsoft.JSInterop;

    /// <summary>
    /// The server side of an open tab: one service scope with the principal of a real sign-in cookie, the
    /// application's own authentication state provider and circuit handler, and real components.
    /// </summary>
    public sealed class TestCircuit : IAsyncDisposable
    {
        private readonly AsyncServiceScope _scope;
        private readonly HtmlRenderer _renderer;
        private readonly Activator _components = new();

        private TestCircuit(AsyncServiceScope scope, HttpClient client, string cookies)
        {
            _scope = scope;
            Client = client;
            Cookies = cookies;
            _renderer = new HtmlRenderer(new ComponentServices(scope.ServiceProvider, _components, Js), scope.ServiceProvider.GetRequiredService<ILoggerFactory>());
        }

        public HttpClient Client { get; }

        public string Cookies { get; }

        public FakeJs Js { get; } = new();

        public IServiceProvider Services => _scope.ServiceProvider;

        public AuthenticationStateProvider Authentication => Services.GetRequiredService<AuthenticationStateProvider>();

        public static async Task<TestCircuit> OpenAsync(PostgresApp app, string tenant, string email)
        {
            var (client, _, cookies) = await app.SignInAsync(tenant, email);
            return await OpenAsync(app, client, cookies);
        }

        public static async Task<TestCircuit> OpenDemoAsync(PostgresApp app)
        {
            var (client, _, cookies) = await app.TryDemoAsync();
            return await OpenAsync(app, client, cookies);
        }

        private static async Task<TestCircuit> OpenAsync(PostgresApp app, HttpClient client, string cookies)
        {
            var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
            var ticket = options.TicketDataFormat.Unprotect(cookies.Split($"{options.Cookie.Name}=")[1].Split(';')[0]);
            var circuit = new TestCircuit(app.Services.CreateAsyncScope(), client, cookies);
            circuit.SetUser(ticket!.Principal);
            await circuit.Services.GetServices<CircuitHandler>().OfType<TenantCircuitHandler>().Single().OnCircuitOpenedAsync(null!, default);
            return circuit;
        }

        public void SetUser(ClaimsPrincipal user)
            => ((IHostEnvironmentAuthenticationStateProvider)Authentication).SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));

        /// <summary>Renders a component and calls one of its event handlers, whatever its markup would show or hide.</summary>
        public async Task RaiseAsync<TComponent>(string handler, Dictionary<string, object?>? parameters = null, Action<Fields>? prepare = null, params object?[] args)
            where TComponent : IComponent
        {
            await _renderer.Dispatcher.InvokeAsync(async () =>
            {
                _components.Created.Clear();
                RenderFragment content = builder =>
                {
                    builder.OpenComponent<TComponent>(0);
                    builder.AddMultipleAttributes(1, parameters!);
                    builder.CloseComponent();
                };
                await _renderer.RenderComponentAsync<CascadingAuthenticationState>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["ChildContent"] = content }));
                var component = _components.Created.OfType<TComponent>().First();
                prepare?.Invoke(new Fields(component));
                var method = typeof(TComponent).GetMethod(handler, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    ?? throw new MissingMethodException(typeof(TComponent).Name, handler);
                await (Task)method.Invoke(component, args)!;
            });
        }

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _scope.DisposeAsync();
        }

        public sealed class Fields(object component)
        {
            public object? this[string name]
            {
                get => Find(name) switch { FieldInfo f => f.GetValue(component), PropertyInfo p => p.GetValue(component), _ => null };
                set
                {
                    switch (Find(name))
                    {
                        case FieldInfo f: f.SetValue(component, value); break;
                        case PropertyInfo p: p.SetValue(component, value); break;
                    }
                }
            }

            private MemberInfo Find(string name)
                => component.GetType().GetMember(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).FirstOrDefault()
                    ?? throw new MissingMemberException(component.GetType().Name, name);
        }

        public sealed class FakeJs : IJSRuntime
        {
            public List<string> Errors { get; } = [];

            public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
            {
                if (identifier == "showToast" && args is [_, "error", ..])
                {
                    Errors.Add((string)args[0]!);
                }

                return default;
            }

            public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken ct, object?[]? args) => InvokeAsync<T>(identifier, args);
        }

        private sealed class Activator : IComponentActivator
        {
            public List<IComponent> Created { get; } = [];

            public IComponent CreateInstance(Type type)
            {
                var component = (IComponent)System.Activator.CreateInstance(type)!;
                Created.Add(component);
                return component;
            }
        }

        private sealed class Navigation : NavigationManager
        {
            public Navigation() => Initialize("https://alpha.crm.test/", "https://alpha.crm.test/");

            protected override void NavigateToCore(string uri, NavigationOptions options)
            {
            }
        }

        private sealed class ComponentServices(IServiceProvider inner, Activator activator, FakeJs js) : IServiceProvider, IKeyedServiceProvider
        {
            private readonly Navigation _navigation = new();

            public object? GetService(Type type)
                => type == typeof(IComponentActivator) ? activator
                    : type == typeof(IJSRuntime) ? js
                    : type == typeof(NavigationManager) ? _navigation
                    : inner.GetService(type);

            public object? GetKeyedService(Type type, object? key) => ((IKeyedServiceProvider)inner).GetKeyedService(type, key);

            public object GetRequiredKeyedService(Type type, object? key) => ((IKeyedServiceProvider)inner).GetRequiredKeyedService(type, key);
        }
    }
}
