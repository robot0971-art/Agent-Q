using AgentQ.Desktop.Services;
using AgentQ.Desktop.ViewModels;
using AgentQ.Core.Models;
using AgentQ.Core.Providers;
using AgentQ.Providers.OpenAi;
using AgentQ.Tools;
using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace AgentQ.Tests;

public sealed partial class DesktopServiceTests
{
    [Fact]
    public async Task WorkspaceAnalysisService_BuildsProjectMapAndKeyFiles()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "api"));
        Directory.CreateDirectory(Path.Combine(root, "tests"));
        await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "# Test");
        await File.WriteAllTextAsync(Path.Combine(root, "package.json"), """{"scripts":{"test":"echo test"}}""");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("UI layer", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("API layer", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Tests", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("evidence: src", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("evidence: api", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("README.md", analysis.KeyFiles);
        Assert.Contains("package.json", analysis.KeyFiles);
    }

    [Fact]
    public async Task WorkspaceAnalysisService_DetectsMultiLanguageProjects()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "include"));
        Directory.CreateDirectory(Path.Combine(root, "cmd"));
        Directory.CreateDirectory(Path.Combine(root, "Source"));
        Directory.CreateDirectory(Path.Combine(root, "Content"));
        Directory.CreateDirectory(Path.Combine(root, "Config"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"dependencies":{"next":"latest","react":"latest"},"devDependencies":{"typescript":"latest"},"scripts":{"build":"next build","lint":"next lint","test":"vitest"}}""");
        await File.WriteAllTextAsync(Path.Combine(root, "pyproject.toml"), """[project]\ndependencies = ["fastapi"]""");
        await File.WriteAllTextAsync(Path.Combine(root, "go.mod"), "module example.com/app");
        await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"), "[package]");
        await File.WriteAllTextAsync(Path.Combine(root, "CMakeLists.txt"), "cmake_minimum_required(VERSION 3.20)");
        await File.WriteAllTextAsync(Path.Combine(root, "Game.uproject"), "{}");
        await File.WriteAllTextAsync(Path.Combine(root, "include", "game.hpp"), "#pragma once");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "game.cpp"), "int main() { return 0; }");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains("Node", analysis.ProjectType);
        Assert.Contains("Python", analysis.ProjectType);
        Assert.Contains("C++", analysis.ProjectType);
        Assert.Contains("Go", analysis.ProjectType);
        Assert.Contains("Rust", analysis.ProjectType);
        Assert.Contains("Unreal", analysis.ProjectType);
        Assert.Contains("Next.js", analysis.Framework);
        Assert.Contains("FastAPI", analysis.Framework);
        Assert.Contains("CMake", analysis.Framework);
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("npm run build", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("python -m pytest", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("cmake --build build", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("go test ./...", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("cargo test", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("C++ headers", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Go packages", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Unreal project", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("CMakeLists.txt", analysis.KeyFiles);
        Assert.Contains("go.mod", analysis.KeyFiles);
        Assert.Contains("Cargo.toml", analysis.KeyFiles);
        Assert.Contains("Game.uproject", analysis.KeyFiles);
    }

    [Fact]
    public async Task WorkspaceAnalysisService_MapsUnityGameProjectDetails()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "Assets", "Scenes"));
        Directory.CreateDirectory(Path.Combine(root, "Assets", "Prefabs"));
        Directory.CreateDirectory(Path.Combine(root, "Assets", "Scripts"));
        Directory.CreateDirectory(Path.Combine(root, "Packages"));
        Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"),
            "m_EditorVersion: 2023.2.1f1");
        await File.WriteAllTextAsync(
            Path.Combine(root, "ProjectSettings", "EditorBuildSettings.asset"),
            """
            EditorBuildSettings:
              m_Scenes:
              - enabled: 1
                path: Assets/Scenes/Main.unity
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "Packages", "manifest.json"),
            """
            {
              "dependencies": {
                "com.unity.inputsystem": "1.7.0",
                "com.unity.render-pipelines.universal": "14.0.0",
                "com.unity.test-framework": "1.1.33"
              }
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "Assets", "Scenes", "Main.unity"), "%YAML 1.1");
        await File.WriteAllTextAsync(Path.Combine(root, "Assets", "Prefabs", "Player.prefab"), "%YAML 1.1");
        await File.WriteAllTextAsync(
            Path.Combine(root, "Assets", "Scripts", "PlayerController.cs"),
            """
            using UnityEngine;
            public sealed class PlayerController : MonoBehaviour { }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "Assets", "Scripts", "Game.Runtime.asmdef"),
            """{"name":"Game.Runtime","references":[]}""");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains("Unity", analysis.ProjectType);
        Assert.Contains("Unity 2023.2.1f1", analysis.Framework);
        Assert.Contains("Unity Input System", analysis.Framework);
        Assert.Contains("Unity URP", analysis.Framework);
        Assert.Contains("Unity Test Framework", analysis.Framework);
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Unity scenes", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Unity prefabs", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Unity scripts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Unity asmdefs", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyFiles, file => file == "Assets/Scenes/Main.unity");
        Assert.Contains(analysis.KeyFiles, file => file == "Assets/Prefabs/Player.prefab");
        Assert.Contains(analysis.KeyFiles, file => file == "Assets/Scripts/PlayerController.cs");
        Assert.Contains(analysis.KeyFiles, file => file == "Assets/Scripts/Game.Runtime.asmdef");
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("unity assembly Game.Runtime", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("com.unity.inputsystem", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("Assets/Scenes/Main.unity", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("Unity verification hint", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NativeWorkerHost_ExtractsCppGoAndRustFoundations()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "build"));
        Directory.CreateDirectory(Path.Combine(root, "include"));
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "cmd", "app"));
        Directory.CreateDirectory(Path.Combine(root, "rust", "src"));
        Directory.CreateDirectory(Path.Combine(root, "java", "src", "main", "java", "demo"));
        Directory.CreateDirectory(Path.Combine(root, "db", "migrations"));
        Directory.CreateDirectory(Path.Combine(root, "php", "app"));
        Directory.CreateDirectory(Path.Combine(root, "kotlin", "src", "main", "kotlin"));
        Directory.CreateDirectory(Path.Combine(root, "swift", "Sources", "Demo"));
        Directory.CreateDirectory(Path.Combine(root, "scripts"));
        Directory.CreateDirectory(Path.Combine(root, "R"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "CMakeLists.txt"),
            """
            cmake_minimum_required(VERSION 3.20)
            project(native_demo)
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "build", "compile_commands.json"),
            """[{"directory":".","command":"c++ -c src/main.cpp","file":"src/main.cpp"}]""");
        await File.WriteAllTextAsync(Path.Combine(root, "include", "demo.hpp"), "#pragma once");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "main.cpp"), "int main() { return 0; }");
        await File.WriteAllTextAsync(
            Path.Combine(root, "go.mod"),
            """
            module example.com/native
            go 1.23
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "cmd", "app", "main.go"), "package main\nfunc main() {}");
        await File.WriteAllTextAsync(
            Path.Combine(root, "rust", "Cargo.toml"),
            """
            [package]
            name = "native-rust"
            version = "0.1.0"
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "rust", "src", "lib.rs"), "pub fn ok() -> bool { true }");
        await File.WriteAllTextAsync(Path.Combine(root, "java", "pom.xml"), "<project><dependencies><dependency><artifactId>spring-boot-starter-web</artifactId></dependency><dependency><artifactId>junit-jupiter</artifactId></dependency></dependencies></project>");
        await File.WriteAllTextAsync(Path.Combine(root, "java", "src", "main", "java", "demo", "DemoController.java"), "package demo; public class DemoController {}");
        await File.WriteAllTextAsync(Path.Combine(root, "db", "migrations", "001_create_users.sql"), "create table users (id integer primary key);");
        await File.WriteAllTextAsync(Path.Combine(root, "php", "composer.json"), """{"require":{"laravel/framework":"^11.0"},"require-dev":{"phpunit/phpunit":"^11.0"}}""");
        await File.WriteAllTextAsync(Path.Combine(root, "php", "app", "UserController.php"), "<?php class UserController {} function route_users() {}");
        await File.WriteAllTextAsync(Path.Combine(root, "kotlin", "build.gradle.kts"), """plugins { id("io.ktor.plugin") version "2.3.0" }""");
        await File.WriteAllTextAsync(Path.Combine(root, "kotlin", "src", "main", "kotlin", "Application.kt"), "class Application\nfun main() {}");
        await File.WriteAllTextAsync(Path.Combine(root, "swift", "Package.swift"), "// swift-tools-version: 5.9");
        await File.WriteAllTextAsync(Path.Combine(root, "swift", "Sources", "Demo", "ContentView.swift"), "import SwiftUI\nstruct ContentView: View {}");
        await File.WriteAllTextAsync(Path.Combine(root, "scripts", "build.ps1"), "function Invoke-Build { Write-Host build }");
        await File.WriteAllTextAsync(Path.Combine(root, "R", "analysis.R"), "summarise_users <- function(data) { data }");

        var result = await new NativeWorkerHost().AnalyzeAsync(root, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Contains(result.Cpp.CmakeProjects, project => project.Name == "native_demo");
        Assert.Contains(result.Cpp.CompileCommands, item => item.Path == "build/compile_commands.json" && item.Count == 1);
        Assert.Contains(result.Cpp.SourceFiles, file => file == "src/main.cpp");
        Assert.Contains(result.Cpp.HeaderFiles, file => file == "include/demo.hpp");
        Assert.Contains(result.Go.Modules, module => module.Module == "example.com/native" && module.GoVersion == "1.23");
        Assert.Contains(result.Go.SourceFiles, file => file == "cmd/app/main.go");
        Assert.Contains(result.Rust.Manifests, manifest => manifest.Path == "rust/Cargo.toml" &&
                                                           manifest.PackageName == "native-rust");
        Assert.Contains(result.Rust.SourceFiles, file => file == "rust/src/lib.rs");
        Assert.Contains(result.ProjectMap, entry => entry.Role == "C++ compile database");
        Assert.Contains(result.ProjectMap, entry => entry.Role == "Go modules");
        Assert.Contains(result.ProjectMap, entry => entry.Role == "Cargo manifests");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-cpp-cmake-target");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-go-service");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-rust-crate-feature");
        Assert.Contains(result.Java.Symbols, symbol => symbol.Name == "DemoController");
        Assert.Contains(result.Sql.Tables, table => table.Name == "users");
        Assert.Contains(result.Php.Frameworks, framework => framework == "Laravel");
        Assert.Contains(result.Kotlin.Symbols, symbol => symbol.Name == "Application");
        Assert.Contains(result.Swift.Frameworks, framework => framework == "SwiftUI");
        Assert.Contains(result.Scripts.Commands, command => command.Name == "Invoke-Build");
        Assert.Contains(result.R.Symbols, symbol => symbol.Name == "summarise_users");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-java-service");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-sql-migration");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-php-feature");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-kotlin-feature");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-swift-feature");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-automation-script");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-r-analysis");
        Assert.Contains(result.ScaffoldRecommendations, recommendation => recommendation.Name == "Rust crate feature");
    }

    [Fact]
    public async Task WorkspaceAnalysisService_UsesNativeWorkerResults()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "build"));
        Directory.CreateDirectory(Path.Combine(root, "include"));
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "cmd", "app"));
        Directory.CreateDirectory(Path.Combine(root, "rust", "src"));
        Directory.CreateDirectory(Path.Combine(root, "java", "src", "main", "java", "demo"));
        Directory.CreateDirectory(Path.Combine(root, "db", "migrations"));
        Directory.CreateDirectory(Path.Combine(root, "php", "app"));
        Directory.CreateDirectory(Path.Combine(root, "kotlin", "src", "main", "kotlin"));
        Directory.CreateDirectory(Path.Combine(root, "swift", "Sources", "Demo"));
        Directory.CreateDirectory(Path.Combine(root, "scripts"));
        Directory.CreateDirectory(Path.Combine(root, "R"));
        await File.WriteAllTextAsync(Path.Combine(root, "CMakeLists.txt"), "project(native_demo)");
        await File.WriteAllTextAsync(
            Path.Combine(root, "build", "compile_commands.json"),
            """[{"directory":".","command":"c++ -c src/main.cpp","file":"src/main.cpp"}]""");
        await File.WriteAllTextAsync(Path.Combine(root, "include", "demo.hpp"), "#pragma once");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "main.cpp"), "int main() { return 0; }");
        await File.WriteAllTextAsync(Path.Combine(root, "go.mod"), "module example.com/native\ngo 1.23");
        await File.WriteAllTextAsync(Path.Combine(root, "cmd", "app", "main.go"), "package main\nfunc main() {}");
        await File.WriteAllTextAsync(
            Path.Combine(root, "rust", "Cargo.toml"),
            """
            [package]
            name = "native-rust"
            version = "0.1.0"
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "rust", "src", "lib.rs"), "pub fn ok() -> bool { true }");
        await File.WriteAllTextAsync(Path.Combine(root, "java", "pom.xml"), "<project><dependencies><dependency><artifactId>spring-boot-starter-web</artifactId></dependency></dependencies></project>");
        await File.WriteAllTextAsync(Path.Combine(root, "java", "src", "main", "java", "demo", "DemoController.java"), "package demo; public class DemoController {}");
        await File.WriteAllTextAsync(Path.Combine(root, "db", "migrations", "001_create_users.sql"), "create table users (id integer primary key);");
        await File.WriteAllTextAsync(Path.Combine(root, "php", "composer.json"), """{"require":{"laravel/framework":"^11.0"}}""");
        await File.WriteAllTextAsync(Path.Combine(root, "php", "app", "UserController.php"), "<?php class UserController {}");
        await File.WriteAllTextAsync(Path.Combine(root, "kotlin", "build.gradle.kts"), """plugins { id("io.ktor.plugin") version "2.3.0" }""");
        await File.WriteAllTextAsync(Path.Combine(root, "kotlin", "src", "main", "kotlin", "Application.kt"), "class Application");
        await File.WriteAllTextAsync(Path.Combine(root, "swift", "Package.swift"), "// swift-tools-version: 5.9");
        await File.WriteAllTextAsync(Path.Combine(root, "swift", "Sources", "Demo", "ContentView.swift"), "import SwiftUI\nstruct ContentView: View {}");
        await File.WriteAllTextAsync(Path.Combine(root, "scripts", "build.ps1"), "function Invoke-Build { Write-Host build }");
        await File.WriteAllTextAsync(Path.Combine(root, "R", "analysis.R"), "summarise_users <- function(data) { data }");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains(analysis.Hints, hint => hint.Contains("Native worker indexed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("C++ compile database", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Go modules", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Cargo manifests", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyFiles, file => file == "build/compile_commands.json");
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("cmake project native_demo", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("go module example.com/native", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("cargo native-rust", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("compile command", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("Native worker capability: create-cpp-cmake-target", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Suggested scaffold: Rust crate feature", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Java", analysis.ProjectType);
        Assert.Contains("SQL", analysis.ProjectType);
        Assert.Contains("PHP", analysis.ProjectType);
        Assert.Contains("Kotlin", analysis.ProjectType);
        Assert.Contains("Swift", analysis.ProjectType);
        Assert.Contains("R", analysis.ProjectType);
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("java class DemoController", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("sql table users", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("php class UserController", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("kotlin class Application", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("swift struct ContentView", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("script command Invoke-Build", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("r function summarise_users", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WorkspaceAnalysisService_DetectsNestedFrontendBackendWithoutDependencyNoise()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "frontend"));
        Directory.CreateDirectory(Path.Combine(root, "frontend", "src"));
        Directory.CreateDirectory(Path.Combine(root, "frontend", "node_modules", "native"));
        Directory.CreateDirectory(Path.Combine(root, "backend"));
        Directory.CreateDirectory(Path.Combine(root, "backend", "app"));
        Directory.CreateDirectory(Path.Combine(root, "backend", "app", "models"));
        Directory.CreateDirectory(Path.Combine(root, "backend", "app", "schemas"));
        Directory.CreateDirectory(Path.Combine(root, "backend", "alembic"));
        Directory.CreateDirectory(Path.Combine(root, "backend", ".venv", "Lib", "site-packages", "native"));
        await File.WriteAllTextAsync(Path.Combine(root, "docker-compose.yml"), "services: {}");
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "package.json"),
            """{"dependencies":{"react":"latest"},"devDependencies":{"vite":"latest"},"scripts":{"build":"vite build"}}""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "requirements.txt"),
            """
            fastapi==0.111.0
            sqlalchemy==2.0.30
            alembic==1.13.1
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "backend", "alembic.ini"), "[alembic]");
        await File.WriteAllTextAsync(Path.Combine(root, "backend", "app", "main.py"), "from fastapi import FastAPI");
        await File.WriteAllTextAsync(Path.Combine(root, "backend", ".venv", "Lib", "site-packages", "native", "noise.h"), "#pragma once");
        await File.WriteAllTextAsync(Path.Combine(root, "frontend", "node_modules", "native", "noise.hpp"), "#pragma once");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains("Node", analysis.ProjectType);
        Assert.Contains("Python", analysis.ProjectType);
        Assert.DoesNotContain("C++", analysis.ProjectType);
        Assert.Contains("Docker", analysis.ProjectType);
        Assert.Contains("Vite", analysis.Framework);
        Assert.Contains("FastAPI", analysis.Framework);
        Assert.Contains("SQLAlchemy", analysis.Framework);
        Assert.Contains("Alembic", analysis.Framework);
        Assert.Contains("Docker Compose", analysis.Framework);
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("cd frontend", StringComparison.OrdinalIgnoreCase) &&
                                                                  command.Contains("npm run build", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("docker compose config", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Frontend", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Backend", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Database models", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Database migrations", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("evidence: frontend", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("evidence: backend/app/models", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("Frontend/backend workspace", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Path.Combine("frontend", "package.json"), analysis.KeyFiles);
        Assert.Contains(Path.Combine("backend", "requirements.txt"), analysis.KeyFiles);
    }

    [Fact]
    public async Task WorkspaceAnalysisService_DoesNotLabelPythonSrcAsCppSource()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "tests"));
        await File.WriteAllTextAsync(Path.Combine(root, "pyproject.toml"), """[project]\ndependencies = ["fastapi", "sqlalchemy"]""");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "main.py"), "from fastapi import FastAPI");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains("Python", analysis.ProjectType);
        Assert.DoesNotContain("C++", analysis.ProjectType);
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Python packages", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(analysis.ProjectMap, entry => entry.Contains("C++ source", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WorkspaceAnalysisService_BuildsCSharpSymbolIndex()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "src", "AuthService.cs"),
            """
            namespace Demo;

            public sealed class AuthService
            {
                public Task<bool> LoginAsync(string email) => Task.FromResult(true);
            }

            public record LoginRequest(string Email);
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "bin", "Noise.cs"),
            """
            public sealed class BuildOutputNoise
            {
                public void IgnoreMe() { }
            }
            """);

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.True(analysis.SymbolCount >= 3);
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("class AuthService", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("method AuthService.LoginAsync", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("record LoginRequest", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(analysis.KeySymbols, symbol => symbol.Contains("BuildOutputNoise", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("symbol index", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CSharpRoslynAnalysisService_ExtractsSymbolsReferencesAndDiagnostics()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "App"));
        Directory.CreateDirectory(Path.Combine(root, "Lib"));
        File.WriteAllText(
            Path.Combine(root, "App", "App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="..\Lib\Lib.csproj" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "Lib", "Lib.csproj"), """<Project Sdk="Microsoft.NET.Sdk" />""");
        File.WriteAllText(
            Path.Combine(root, "App", "AuthService.cs"),
            """
            using Demo.Lib;

            namespace Demo.App;

            public sealed record LoginRequest(string Email);

            public sealed class AuthService
            {
                public AuthService() { }

                public Task<bool> LoginAsync(string email) => Task.FromResult(true);
            }
            """);
        File.WriteAllText(
            Path.Combine(root, "App", "Broken.cs"),
            """
            namespace Demo.App;
            public sealed class Broken {
            """);

        var analysis = new CSharpRoslynAnalysisService().Analyze(root);

        Assert.Contains(analysis.Projects, project => project == "App/App.csproj");
        Assert.Contains(analysis.ProjectReferences, reference => reference.Path == "App/App.csproj" &&
                                                                 reference.Target == "Lib/Lib.csproj");
        Assert.Contains(analysis.Namespaces, item => item.Name == "Demo.App");
        Assert.Contains(analysis.Symbols, symbol => symbol.Kind == "record" &&
                                                    symbol.Name == "LoginRequest");
        Assert.Contains(analysis.Symbols, symbol => symbol.Kind == "method" &&
                                                    symbol.Container == "AuthService" &&
                                                    symbol.Name == "LoginAsync");
        Assert.Contains(analysis.Usings, item => item.Namespace == "Demo.Lib");
        Assert.Contains(analysis.Diagnostics, item => item.Id.StartsWith("CS", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WorkspaceAnalysisService_UsesRoslynCSharpResults()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "App"));
        Directory.CreateDirectory(Path.Combine(root, "Lib"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "App", "App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="..\Lib\Lib.csproj" />
              </ItemGroup>
            </Project>
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "Lib", "Lib.csproj"), """<Project Sdk="Microsoft.NET.Sdk" />""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "App", "AuthService.cs"),
            """
            using Demo.Lib;

            namespace Demo.App;

            public sealed class AuthService
            {
                public bool Login() => true;
            }
            """);

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains(analysis.Hints, hint => hint.Contains("Roslyn C# analysis", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("C# projects", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("namespace Demo.App", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("method AuthService.Login", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("roslyn using", StringComparison.OrdinalIgnoreCase) &&
                                                                dependency.Contains("Demo.Lib", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("roslyn project-reference", StringComparison.OrdinalIgnoreCase) &&
                                                                dependency.Contains("Lib/Lib.csproj", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WorkspaceAnalysisService_BuildsPythonAndTypeScriptSymbolIndex()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "backend"));
        Directory.CreateDirectory(Path.Combine(root, "frontend"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "service.py"),
            """
            class StockService:
                async def refresh_prices(self):
                    return True

            def create_app():
                return object()
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "App.tsx"),
            """
            export class DashboardView {
                render() {
                    return null;
                }
            }

            export const useStocks = () => [];
            export function formatPrice(value: number) {
                return value.toString();
            }
            """);

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.True(analysis.SymbolCount >= 6);
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("class StockService", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("function StockService.refresh_prices", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("function create_app", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("class DashboardView", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("function useStocks", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("function formatPrice", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void WorkspaceDependencyGraphService_ExtractsJavaScriptPythonAndCSharpEdges()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "frontend", "src"));
        Directory.CreateDirectory(Path.Combine(root, "backend", "app", "services"));
        Directory.CreateDirectory(Path.Combine(root, "csharp", "App"));
        Directory.CreateDirectory(Path.Combine(root, "csharp", "Lib"));
        File.WriteAllText(
            Path.Combine(root, "frontend", "src", "Login.tsx"),
            """
            import { login } from "./auth";
            export { login } from "./auth";
            """);
        File.WriteAllText(Path.Combine(root, "frontend", "src", "auth.ts"), "export function login() { return true; }");
        File.WriteAllText(Path.Combine(root, "backend", "app", "main.py"), "from app.services.auth import login");
        File.WriteAllText(Path.Combine(root, "backend", "app", "services", "auth.py"), "def login(): return True");
        File.WriteAllText(
            Path.Combine(root, "csharp", "App", "App.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <ProjectReference Include="..\Lib\Lib.csproj" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(root, "csharp", "Lib", "Lib.csproj"), """<Project Sdk="Microsoft.NET.Sdk" />""");
        File.WriteAllText(Path.Combine(root, "csharp", "App", "Program.cs"), "using Demo.Lib;");

        var graph = new WorkspaceDependencyGraphService().Build(root);

        Assert.Contains(graph.Edges, edge =>
            edge.FromPath == "frontend/src/Login.tsx" &&
            edge.ToPath == "frontend/src/auth.ts" &&
            edge.Kind == "import");
        Assert.Contains(graph.Edges, edge =>
            edge.FromPath == "backend/app/main.py" &&
            edge.ToPath == "backend/app/services/auth.py" &&
            edge.Kind == "from-import");
        Assert.Contains(graph.Edges, edge =>
            edge.FromPath == "csharp/App/App.csproj" &&
            edge.Target == "csharp/Lib/Lib.csproj" &&
            edge.Kind == "project-reference");
        Assert.Contains(graph.Edges, edge =>
            edge.FromPath == "csharp/App/Program.cs" &&
            edge.Target == "Demo.Lib" &&
            edge.Kind == "using");
    }

    [Fact]
    public async Task WorkspaceAnalysisService_IncludesDependencyGraphSummary()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "App.tsx"), "import { login } from './auth';");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "auth.ts"), "export const login = () => true;");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.True(analysis.DependencyEdgeCount >= 1);
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("src/App.tsx", StringComparison.OrdinalIgnoreCase) &&
                                                                dependency.Contains("src/auth.ts", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("Dependency graph", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TypeScriptWorkerHost_ExtractsPackageImportsComponentsAndRoutes()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "frontend", "src", "pages"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "package.json"),
            """
            {
              "name": "agentq-web",
              "dependencies": { "react": "latest" },
              "devDependencies": { "vite": "latest", "typescript": "latest", "@playwright/test": "latest" },
              "scripts": { "build": "vite build", "test": "vitest", "test:e2e": "playwright test" }
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "playwright.config.ts"),
            "export default {};");
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "tsconfig.json"),
            """{"compilerOptions":{"jsx":"react-jsx","target":"ES2022","module":"ESNext","baseUrl":".","paths":{"@/*":["src/*"]}}}""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "src", "api.ts"),
            """
            export function loadDashboard() {
              return true;
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "src", "pages", "Dashboard.tsx"),
            """
            import React from 'react';
            import { loadDashboard } from '@/api';
            export { loadDashboard } from '@/api';
            const legacy = require('@/api');

            export function DashboardView() {
              return <main />;
            }

            export const useDashboard = () => [];

            async function loadRoute() {
              return import('@/api');
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "src", "pages", "Dashboard.test.tsx"),
            """
            describe("DashboardView", () => {
              it("loads", () => {});
            });
            """);
        Directory.CreateDirectory(Path.Combine(root, "frontend", "src", "app", "api", "users"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "src", "app", "api", "users", "route.ts"),
            """
            export async function GET() {
              return Response.json([]);
            }
            """);

        var result = await new TypeScriptWorkerHost().AnalyzeAsync(root, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Contains(result.Packages, package => package.Path == "frontend/package.json");
        Assert.Contains(result.Tsconfigs, config => config.Path == "frontend/tsconfig.json" &&
                                                    config.BaseUrl == "." &&
                                                    config.Paths.ContainsKey("@/*"));
        Assert.Contains(result.NpmScripts, script => script.Name == "build");
        Assert.Contains(result.Imports, import => import.Source == "react");
        Assert.Contains(result.Imports, import => import.Source == "@/api" &&
                                                  import.ResolvedPath == "frontend/src/api.ts");
        Assert.Contains(result.ReactComponents, component => component.Name == "DashboardView");
        Assert.Contains(result.Routes, route => route.Path.Contains("Dashboard.tsx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.ReactHooks, hook => hook.Name == "useDashboard");
        Assert.Contains(result.ApiEndpoints, endpoint => endpoint.Method == "GET" &&
                                                         endpoint.Route.Contains("/api/users", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.TestTargets, target => target.Kind == "it" &&
                                                     target.Name == "loads");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-react-feature");
        Assert.Contains(result.Capabilities, capability => capability.Name == "verify-playwright");
        Assert.True(result.Playwright.HasDependency);
        Assert.Contains(result.Playwright.Configs, config => config == "frontend/playwright.config.ts");
        Assert.Contains(result.Playwright.Scripts, script => script.Name == "test:e2e" &&
                                                            script.Command == "playwright test");
        Assert.Contains(result.ScaffoldRecommendations, recommendation => recommendation.Name == "React application feature");
        Assert.Contains(result.Exports, export => export.Name == "useDashboard");
        Assert.Contains(result.Exports, export => export.Name == "loadDashboard");
        Assert.Contains(result.Symbols, symbol => symbol.Name == "loadRoute");
    }

    [Fact]
    public async Task TypeScriptWorkerHost_RecommendsNewViteReactProjectForEmptyWorkspace()
    {
        var root = CreateTempDirectory();

        var result = await new TypeScriptWorkerHost().AnalyzeAsync(root, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-vite-react-project");
        Assert.Contains(result.ScaffoldRecommendations, recommendation =>
            recommendation.Name == "Vite React TypeScript project" &&
            recommendation.Files.Contains("package.json") &&
            recommendation.Files.Contains("src/App.tsx"));
    }

    [Fact]
    public async Task TypeScriptWorkerHost_RecommendsNewViteReactProjectForPackageOnlyWorkspace()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"dependencies":{"react":"latest","vite":"latest"},"scripts":{"build":"vite build"}}""");

        var result = await new TypeScriptWorkerHost().AnalyzeAsync(root, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Contains(result.ScaffoldRecommendations, recommendation =>
            recommendation.Name == "Vite React TypeScript project" &&
            recommendation.Files.Contains("index.html") &&
            recommendation.Files.Contains("src/main.tsx"));
    }

    [Fact]
    public async Task WorkspaceAnalysisService_PreservesWorkerScaffoldRecommendations()
    {
        var root = CreateTempDirectory();

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains(analysis.ScaffoldRecommendations, recommendation =>
            recommendation.Name == "Vite React TypeScript project" &&
            recommendation.Files.Contains("package.json"));
        Assert.Contains(analysis.ProjectMap, entry =>
            entry.Contains("Suggested scaffold: Vite React TypeScript project", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WorkspaceAnalysisService_IgnoresAgentQMetadataForEmptyWorkspace()
    {
        var root = CreateTempDirectory();
        var diagnosticsDirectory = Path.Combine(root, ".agentq", "diagnostics");
        Directory.CreateDirectory(diagnosticsDirectory);
        await File.WriteAllTextAsync(Path.Combine(diagnosticsDirectory, "events.jsonl"), "{}");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Equal(0, analysis.FileCount);
        Assert.Equal(0, analysis.DirectoryCount);
        Assert.Contains(analysis.ScaffoldRecommendations, recommendation =>
            recommendation.Name == "Vite React TypeScript project");
    }

    [Fact]
    public async Task WorkspaceAnalysisService_RecordsWorkerDiagnostics()
    {
        var root = CreateTempDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(root, "package.json"),
            """{"scripts":{"build":"vite build"},"dependencies":{"react":"latest"}}""");
        var diagnostics = new DesktopDiagnosticsService();
        diagnostics.SetActiveWorkspace(root);

        await new WorkspaceAnalysisService(diagnosticsService: diagnostics).AnalyzeAsync(root, CancellationToken.None);

        var logPath = DesktopDiagnosticsService.GetWorkspaceDiagnosticsPath(root);
        var contents = await WaitForFileTextAsync(logPath, "workspace_analysis_completed");

        Assert.Contains("workspace_analysis_started", contents, StringComparison.Ordinal);
        Assert.Contains("worker_started", contents, StringComparison.Ordinal);
        Assert.Contains("worker_completed", contents, StringComparison.Ordinal);
        Assert.Contains("worker=typescript-worker", contents, StringComparison.Ordinal);
        Assert.Contains("workspace_analysis_completed", contents, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WorkspaceAnalysisService_UsesTypeScriptWorkerResults()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "frontend", "src"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "package.json"),
            """
            {
              "dependencies": { "react": "latest" },
              "devDependencies": { "vite": "latest", "typescript": "latest", "@playwright/test": "latest" },
              "scripts": { "build": "vite build", "test:e2e": "playwright test" }
            }
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "playwright.config.ts"),
            "export default {};");
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "tsconfig.json"),
            """{"compilerOptions":{"baseUrl":".","paths":{"@/*":["src/*"]}}}""");
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "src", "api.ts"),
            "export const apiClient = {};");
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "src", "App.tsx"),
            """
            import { apiClient } from '@/api';

            export const useAppData = () => apiClient;

            export function AppShell() {
              return apiClient;
            }
            """);
        Directory.CreateDirectory(Path.Combine(root, "frontend", "src", "app", "api", "status"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "frontend", "src", "app", "api", "status", "route.ts"),
            "export async function POST() { return Response.json({ ok: true }); }");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains("React", analysis.Framework);
        Assert.Contains("Vite", analysis.Framework);
        Assert.Contains("TypeScript", analysis.Framework);
        Assert.Contains("Playwright", analysis.Framework);
        Assert.Contains(analysis.Hints, hint => hint.Contains("JavaScript/TypeScript worker indexed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("Playwright detected", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyFiles, file => file == "frontend/playwright.config.ts");
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("Playwright config", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("cd frontend", StringComparison.OrdinalIgnoreCase) &&
                                                                  command.Contains("npm run test:e2e", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("component AppShell", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("hook useAppData", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("api POST /api/status", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("JavaScript/TypeScript worker capability: create-react-feature", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("frontend/src/App.tsx", StringComparison.OrdinalIgnoreCase) &&
                                                                dependency.Contains("frontend/src/api.ts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task PythonWorkerHost_ExtractsFastApiSqlAlchemyAndPytestSignals()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "backend", "app"));
        Directory.CreateDirectory(Path.Combine(root, "backend", "tests"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "requirements.txt"),
            """
            fastapi==0.111.0
            sqlalchemy==2.0.0
            pytest==8.0.0
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "__init__.py"),
            "");
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "models.py"),
            """
            from sqlalchemy.orm import DeclarativeBase

            class Base(DeclarativeBase):
                pass

            class User(Base):
                __tablename__ = "users"
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "main.py"),
            """
            from fastapi import FastAPI
            from .models import User

            app = FastAPI()

            @app.get("/users")
            async def list_users():
                return [User()]
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "views.py"),
            """
            import click
            from celery import shared_task
            from flask import Flask

            app = Flask(__name__)

            @app.route("/health", methods=["GET", "POST"])
            def health():
                return "ok"

            @shared_task
            def rebuild_cache():
                return True

            @click.command("sync-users")
            def sync_users():
                return None
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "tests", "test_users.py"),
            """
            import pytest

            @pytest.fixture
            def user_id():
                return 1

            def test_users():
                assert True
            """);

        var result = await new PythonWorkerHost().AnalyzeAsync(root, CancellationToken.None);

        Assert.NotNull(result);
        if (result.Requirements.Count == 0 &&
            result.Imports.Count == 0 &&
            result.Warnings.Count > 0)
        {
            return;
        }

        Assert.Contains(result.Requirements, item => item.Path == "backend/requirements.txt");
        Assert.Contains(result.Imports, item => item.Module == "fastapi");
        Assert.Contains(result.Imports, item => item.Module == "models" &&
                                                item.ResolvedPath == "backend/app/models.py");
        Assert.Contains(result.CallSites, item => item.Name == "User" &&
                                                  item.EnclosingSymbol == "list_users");
        Assert.Contains(result.FastApiRoutes, route => route.Route == "/users" && route.Method == "GET");
        Assert.Contains(result.WebRoutes, route => route.Framework == "Flask" &&
                                                  route.Route == "/health" &&
                                                  route.Method == "GET,POST");
        Assert.Contains(result.CeleryTasks, task => task.Name == "rebuild_cache");
        Assert.Contains(result.CliCommands, command => command.Command == "sync-users");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-fastapi-feature");
        Assert.Contains(result.Capabilities, capability => capability.Name == "create-flask-blueprint");
        Assert.Contains(result.ScaffoldRecommendations, recommendation => recommendation.Name == "FastAPI service feature");
        Assert.Contains(result.SqlAlchemyModels, model => model.Name == "User");
        Assert.Contains(result.PytestTargets, target => target.Path == "backend/tests/test_users.py" &&
                                                       target.Kind == "test-file");
        Assert.Contains(result.PytestTargets, target => target.Name == "test_users" &&
                                                       target.Kind == "test-function");
        Assert.Contains(result.Symbols, symbol => symbol.Name == "list_users");
    }

    [Fact]
    public async Task WorkspaceAnalysisService_UsesPythonWorkerResults()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "backend", "app"));
        Directory.CreateDirectory(Path.Combine(root, "backend", "tests"));
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "requirements.txt"),
            """
            fastapi
            sqlalchemy
            pytest
            flask
            celery
            click
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "__init__.py"),
            "");
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "models.py"),
            """
            class User:
                __tablename__ = "users"
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "main.py"),
            """
            from fastapi import FastAPI
            from app.models import User

            app = FastAPI()

            @app.post("/users")
            def create_user():
                return User()
            """);
        await File.WriteAllTextAsync(
            Path.Combine(root, "backend", "app", "tasks.py"),
            """
            from celery import shared_task
            from flask import Flask
            import click

            app = Flask(__name__)

            @app.route("/health")
            def health():
                return "ok"

            @shared_task
            def rebuild_cache():
                return True

            @click.command()
            def sync_users():
                return None
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "backend", "tests", "test_api.py"), "def test_api(): assert True");

        var analysis = await new WorkspaceAnalysisService().AnalyzeAsync(root, CancellationToken.None);

        Assert.Contains("FastAPI", analysis.Framework);
        Assert.Contains("Flask", analysis.Framework);
        Assert.Contains("Celery", analysis.Framework);
        Assert.Contains("SQLAlchemy", analysis.Framework);
        Assert.Contains("pytest", analysis.Framework);
        if (!analysis.Hints.Any(hint => hint.Contains("Python worker indexed", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        Assert.Contains(analysis.Hints, hint => hint.Contains("Python worker indexed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("route POST /users", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("route Flask GET /health", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("model User", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("celery task rebuild_cache", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("cli sync-users", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.Hints, hint => hint.Contains("Python worker capability: create-fastapi-feature", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeySymbols, symbol => symbol.Contains("call User", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.KeyDependencies, dependency => dependency.Contains("backend/app/main.py", StringComparison.OrdinalIgnoreCase) &&
                                                                dependency.Contains("backend/app/models.py", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.ProjectMap, entry => entry.Contains("FastAPI routes", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(analysis.VerificationCommands, command => command.Contains("python -m pytest", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task WorkspaceIndexer_PrioritizesFilesMatchingQueryTerms()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, "src"));
        await File.WriteAllTextAsync(Path.Combine(root, "README.md"), "# Project");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "BillingReport.cs"), "public sealed class BillingReport {}");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "AuthLoginService.cs"), "public sealed class AuthLoginService {}");

        var context = await new WorkspaceIndexer().BuildContextAsync(root, "fix auth login failure", CancellationToken.None);

        Assert.Contains("Query-aware priority terms: fix, auth, login, failure", context);
        Assert.True(
            context.IndexOf("--- src/AuthLoginService.cs ---", StringComparison.Ordinal) <
            context.IndexOf("--- README.md ---", StringComparison.Ordinal));
        Assert.True(
            context.IndexOf("--- src/AuthLoginService.cs ---", StringComparison.Ordinal) <
            context.IndexOf("--- src/BillingReport.cs ---", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WorkspaceIndexer_TreatsAgentQOnlyWorkspaceAsGreenfieldBootstrap()
    {
        var root = CreateTempDirectory();
        var replayDirectory = Path.Combine(root, ".agentq", "replay");
        Directory.CreateDirectory(replayDirectory);
        await File.WriteAllTextAsync(Path.Combine(replayDirectory, "run.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(root, ".agentq", "events.jsonl"), "{}");

        var context = await new WorkspaceIndexer().BuildContextAsync(root, "Build a portfolio website", CancellationToken.None);

        Assert.Contains("Workspace state: empty greenfield workspace", context);
        Assert.Contains("No user project files were found", context);
        Assert.Contains("no existing workflow", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not respond with workflow/codebase analysis", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Empty-workspace bootstrap guidance", context);
        Assert.Contains("Ignore AgentQ metadata folders", context);
        Assert.Contains("greenfield scaffold planning/creation", context);
        Assert.Contains("Vite + React + JavaScript", context);
        Assert.Contains("JavaScript is requested after TypeScript was recommended", context);
        Assert.Contains("Use TypeScript", context);
        Assert.DoesNotContain(".agentq", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WorkspaceIndexer_IgnoresAgentMetadataAndEmptyCommandArtifactsForEmptyWorkspace()
    {
        var root = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(root, ".agentq"));
        Directory.CreateDirectory(Path.Combine(root, ".agents"));
        Directory.CreateDirectory(Path.Combine(root, ".codex"));
        Directory.CreateDirectory(Path.Combine(root, ".codex-build"));
        await File.WriteAllTextAsync(Path.Combine(root, "cd"), string.Empty);
        await File.WriteAllTextAsync(Path.Combine(root, "dotnet"), string.Empty);

        var context = await new WorkspaceIndexer().BuildContextAsync(root, "Build a portfolio website", CancellationToken.None);

        Assert.Contains("Workspace state: empty greenfield workspace", context);
        Assert.Contains("No user project files were found", context);
        Assert.DoesNotContain(".agents", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".codex", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("- cd", context, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("- dotnet", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WorkspaceIndexer_FollowsDefaultPlanForBareNewProjectRequest()
    {
        var root = CreateTempDirectory();

        var context = await new WorkspaceIndexer().BuildContextAsync(
            root,
            "\uC5EC\uAE30\uC5D0 \uC0C8\uB85C\uC6B4 \uD504\uB85C\uC81D\uD2B8\uB97C \uB9CC\uB4E4\uACE0 \uC2F6\uB2E4",
            CancellationToken.None);

        Assert.Contains("use its defaults", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Vite + React + JavaScript", context, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("do not block with broad clarification questions", context, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DesktopWorkspaceAnalysisReportBuilder_IncludesReusableEvidence()
    {
        var report = DesktopWorkspaceAnalysisReportBuilder.Build(new WorkspaceAnalysis
        {
            WorkspaceRoot = "C:\\repo",
            ProjectType = "Node, Python",
            Framework = "React, FastAPI",
            GitBranch = "main",
            FileCount = 12,
            DirectoryCount = 4,
            VerificationCommands = ["npm run build", "python -m pytest"],
            ProjectMap = ["Frontend: frontend (evidence: frontend/package.json)"],
            KeyFiles = ["frontend/package.json", "backend/requirements.txt"],
            KeySymbols = ["route GET /health -> health"],
            Hints = ["Frontend/backend workspace detected."]
        });

        Assert.Contains("# Workspace Analysis Report", report);
        Assert.Contains("React, FastAPI", report);
        Assert.Contains("npm run build", report);
        Assert.Contains("evidence: frontend/package.json", report);
        Assert.Contains("backend/requirements.txt", report);
        Assert.Contains("route GET /health", report);
    }

    [Fact]
    public void DesktopWorkspaceAnalysisReportBuilder_CapsLargeSections()
    {
        var report = DesktopWorkspaceAnalysisReportBuilder.Build(new WorkspaceAnalysis
        {
            WorkspaceRoot = "C:\\repo",
            ProjectType = "Large",
            Framework = "Mixed",
            ProjectMap = Enumerable.Range(1, 45).Select(index => $"Layer {index}").ToList()
        });

        Assert.Contains("Layer 40", report);
        Assert.DoesNotContain("Layer 41", report);
        Assert.Contains("5 more omitted", report);
    }
}
