using System;
using System.IO;
using ERPEZ.Api.Extensions;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dashboard.Application.UnitTests.Extensions;

public class ConfigurationExtensionsTests
{
    [Fact]
    public void ConfigureAppConfiguration_EnvironmentVariablesOverrideUserSecretsAndAppSettings()
    {
        const string key = "ConnectionStrings__DefaultConnection";
        var priorValue = Environment.GetEnvironmentVariable(key);
        const string expectedOverride = "Host=localhost;Port=5432;Database=erpez_b06_runtime_test_20261228;Username=test_only";

        try
        {
            Environment.SetEnvironmentVariable(key, expectedOverride);
            var apiContentRoot = Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Dashboard.Api"));
            if (!File.Exists(Path.Combine(apiContentRoot, "appsettings.json")))
            {
                apiContentRoot = @"C:\Users\User\Documents\ERP BE\apps\backend\Dashboard\Dashboard.Api";
            }

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = "Development",
                ContentRootPath = apiContentRoot
            });

            ERPEZ.Api.Extensions.ConfigurationExtensions.ConfigureAppConfiguration(builder);

            builder.Configuration.GetConnectionString("DefaultConnection").Should().Be(expectedOverride);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, priorValue);
        }
    }
}
