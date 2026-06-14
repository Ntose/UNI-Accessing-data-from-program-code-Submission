using System;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using System.Threading.Tasks;
using Xunit;

Console.WriteLine("=== Test Runner ===\n");

// --- Helper: colored output ---
void WriteLineColor(string text, ConsoleColor fg)
{
    var prev = Console.ForegroundColor;
    Console.ForegroundColor = fg;
    Console.WriteLine(text);
    Console.ForegroundColor = prev;
}

void WriteSeparator(char c = '─', ConsoleColor fg = ConsoleColor.DarkGray)
{
    int width;
    try { width = Console.WindowWidth > 0 ? Console.WindowWidth - 1 : 79; }
    catch (System.IO.IOException) { width = 79; }
    WriteLineColor(new string(c, width), fg);
}

// Attempt to locate the built ORM.Tests.dll by searching parent directories.
// Tries both Debug and Release configurations.
string FindTestAssembly()
{
    var baseDir = AppContext.BaseDirectory;
    var dir = new System.IO.DirectoryInfo(baseDir);
    for (int i = 0; i < 8 && dir != null; i++)
    {
        foreach (var config in new[] { "Debug", "Release" })
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "..", "ORM.Tests", "bin", config, "net10.0", "ORM.Tests.dll");
            var full = System.IO.Path.GetFullPath(candidate);
            if (System.IO.File.Exists(full)) return full;
        }
        dir = dir.Parent;
    }
    return string.Empty;
}

var assemblyPath = FindTestAssembly();
Console.WriteLine($"Looking for ORM.Tests.dll relative to {AppContext.BaseDirectory}...");
if (string.IsNullOrEmpty(assemblyPath))
{
    Console.WriteLine("Test assembly not found. Build the ORM.Tests project first (dotnet build ../ORM.Tests).\n");
    return;
}
Console.WriteLine($"Loading tests from: {assemblyPath}");
var testAssembly = Assembly.LoadFrom(assemblyPath);

// Re-scan logic shared between initial load and rebuild
List<TestInfo> ScanTests(Assembly asm)
{
    return asm.GetTypes()
        .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
        .Where(m => m.GetCustomAttributes().Any(a => a.GetType().Name == "FactAttribute" || a.GetType().Name == "TheoryAttribute"))
        .Select((m, i) => new TestInfo(i + 1, m, m.DeclaringType))
        .ToList();
}

var testMethods = ScanTests(testAssembly);

if (!testMethods.Any())
{
    Console.WriteLine("No tests found in the test assembly.");
    return;
}

void PrintMenu()
{
    Console.WriteLine("Available tests:");
    foreach (var t in testMethods)
    {
        var typeName = t.DeclaringType?.Name ?? "<UnknownType>";
        Console.WriteLine($"  {t.Index}. {typeName}.{t.Method.Name}");
    }
    Console.WriteLine("\nOptions:");
    Console.WriteLine("  [number] - run that test");
    Console.WriteLine("  a        - run all tests using 'dotnet test'");
    Console.WriteLine("  r        - rebuild tests (dotnet build ../ORM.Tests)");
    Console.WriteLine("  q        - quit");
}

while (true)
{
    Console.WriteLine();
    PrintMenu();
    Console.Write("Enter choice: ");
    var input = Console.ReadLine()?.Trim();
    if (string.IsNullOrEmpty(input)) continue;
    if (input.Equals("q", StringComparison.OrdinalIgnoreCase)) break;
    if (input.Equals("r", StringComparison.OrdinalIgnoreCase))
    {
        WriteSeparator();
        Console.WriteLine("Rebuilding tests...");
        var build = Process.Start(new ProcessStartInfo("dotnet", "build ..\\ORM.Tests")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        });
        if (build != null)
        {
            string stdout = build.StandardOutput.ReadToEnd();
            string stderr = build.StandardError.ReadToEnd();
            build.WaitForExit();
            if (build.ExitCode == 0)
            {
                Console.WriteLine("Rebuild succeeded. Reloading assembly...");
                try
                {
                    assemblyPath = FindTestAssembly();
                    if (!string.IsNullOrEmpty(assemblyPath))
                    {
                        testAssembly = Assembly.LoadFrom(assemblyPath);
                        testMethods = ScanTests(testAssembly);
                        Console.WriteLine($"Re-scanned: {testMethods.Count} test(s) found.");
                    }
                    else
                    {
                        Console.WriteLine("Warning: could not locate test assembly after rebuild.");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Failed to reload assembly: {ex.Message}");
                }
            }
            else
            {
                Console.WriteLine("Build failed. Output:");
                Console.WriteLine(stdout);
                if (!string.IsNullOrEmpty(stderr))
                {
                    WriteLineColor(stderr, ConsoleColor.Red);
                }
            }
        }
        WriteSeparator();
        Console.WriteLine();
        continue;
    }
    if (input.Equals("a", StringComparison.OrdinalIgnoreCase) || input == "0")
    {
        Console.WriteLine($"Running all {testMethods.Count} tests...\n");
        WriteSeparator();

        int passed = 0;
        int failed = 0;
        var failures = new System.Collections.Generic.List<string>();
        var sw = Stopwatch.StartNew();

        foreach (var test in testMethods)
        {
            Console.Write($"  [{test.Index,3}/{testMethods.Count}] {test.DeclaringType?.Name}.{test.Method.Name} ... ");

            var testParams = test.Method.GetParameters();
            Type? testDeclType = test.DeclaringType;

            if (testDeclType == null || testParams.Length > 0 ||
                (!test.Method.IsStatic && !testDeclType.GetConstructors().Any(c => c.GetParameters().Length == 0)))
            {
                // Fall back to dotnet test --filter for parameterized / complex tests
                try
                {
                    var allProjDir = System.IO.Path.GetDirectoryName(assemblyPath)!;
                    var projPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(allProjDir, "..", "..", "..", "ORM.Tests.csproj"));
                    var fqName = $"{testDeclType?.FullName}.{test.Method.Name}";

                    var psi = new ProcessStartInfo("dotnet", $"test \"{projPath}\" --filter \"FullyQualifiedName={fqName}\" --nologo")
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        string stdout = proc.StandardOutput.ReadToEnd();
                        string stderr = proc.StandardError.ReadToEnd();
                        proc.WaitForExit();

                        if (proc.ExitCode == 0)
                        {
                            WriteLineColor("PASS", ConsoleColor.Green);
                            passed++;
                        }
                        else
                        {
                            WriteLineColor("FAIL", ConsoleColor.Red);
                            failed++;
                            failures.Add($"{testDeclType?.Name}.{test.Method.Name}");
                            // Show the error summary line from dotnet test output
                            var errorLines = (stderr + stdout).Split('\n')
                                .Where(l => l.Contains("Failed") || l.Contains("Error") || l.Contains("error"))
                                .Select(l => l.Trim())
                                .Where(l => l.Length > 0);
                            foreach (var line in errorLines.Take(3))
                                WriteLineColor($"        {line}", ConsoleColor.DarkYellow);
                        }
                    }
                    else
                    {
                        WriteLineColor("SKIP (could not start process)", ConsoleColor.Yellow);
                    }
                }
                catch (Exception ex)
                {
                    WriteLineColor("FAIL", ConsoleColor.Red);
                    failed++;
                    failures.Add($"{testDeclType?.Name}.{test.Method.Name}");
                    WriteLineColor($"        {ex.GetType().Name}: {ex.Message}", ConsoleColor.DarkYellow);
                }
            }
            else
            {
                object? instance = null;
                try
                {
                    instance = test.Method.IsStatic ? null : Activator.CreateInstance(testDeclType);
                    if (instance == null && !test.Method.IsStatic)
                    {
                        WriteLineColor("FAIL (could not create instance)", ConsoleColor.Red);
                        failed++;
                        failures.Add($"{testDeclType.Name}.{test.Method.Name}");
                        continue;
                    }

                    // If the test class implements IAsyncLifetime, initialize it first
                    if (instance is IAsyncLifetime asyncLifetime)
                    {
                        var initTask = asyncLifetime.InitializeAsync();
                        if (initTask != null)
                            initTask.GetAwaiter().GetResult();
                    }

                    var result = test.Method.Invoke(instance, null);

                    // If the test method returns a Task, await it
                    if (result is Task task)
                        task.GetAwaiter().GetResult();

                    WriteLineColor("PASS", ConsoleColor.Green);
                    passed++;
                }
                catch (TargetInvocationException tie)
                {
                    var innerEx = tie.InnerException ?? tie;
                    WriteLineColor("FAIL", ConsoleColor.Red);
                    failed++;
                    failures.Add($"{testDeclType.Name}.{test.Method.Name}");
                    WriteLineColor($"        {innerEx.GetType().Name}: {innerEx.Message}", ConsoleColor.DarkYellow);
                }
                catch (Exception ex)
                {
                    WriteLineColor("FAIL", ConsoleColor.Red);
                    failed++;
                    failures.Add($"{testDeclType.Name}.{test.Method.Name}");
                    WriteLineColor($"        {ex.GetType().Name}: {ex.Message}", ConsoleColor.DarkYellow);
                }
                finally
                {
                    // Cleanup: call DisposeAsync if IAsyncLifetime, then dispose
                    if (instance is IAsyncLifetime asyncLifetime)
                    {
                        try
                        {
                            var disposeTask = asyncLifetime.DisposeAsync();
                            if (disposeTask != null)
                                disposeTask.GetAwaiter().GetResult();
                        }
                        catch (Exception ex)
                        {
                            WriteLineColor($"        Warning: DisposeAsync threw: {ex.Message}", ConsoleColor.Yellow);
                        }
                    }
                    else if (instance is IAsyncDisposable asyncDisposable)
                    {
                        try
                        {
                            var disposeTask = asyncDisposable.DisposeAsync();
                            if (disposeTask != null)
                                disposeTask.GetAwaiter().GetResult();
                        }
                        catch (Exception ex)
                        {
                            WriteLineColor($"        Warning: IAsyncDisposable threw: {ex.Message}", ConsoleColor.Yellow);
                        }
                    }
                    else if (instance is IDisposable disposable)
                    {
                        try { disposable.Dispose(); }
                        catch (Exception ex)
                        {
                            WriteLineColor($"        Warning: IDisposable threw: {ex.Message}", ConsoleColor.Yellow);
                        }
                    }
                }
            }
        }

        sw.Stop();
        WriteSeparator('═', ConsoleColor.White);
        Console.WriteLine();
        Console.Write("  Summary: ");
        WriteLineColor($"{passed} passed", passed > 0 ? ConsoleColor.Green : ConsoleColor.DarkGray);
        Console.Write("           ");
        WriteLineColor($"{failed} failed", failed > 0 ? ConsoleColor.Red : ConsoleColor.DarkGray);
        Console.WriteLine($"           {testMethods.Count} total  |  {sw.Elapsed.TotalSeconds:F1}s elapsed");
        if (failures.Any())
        {
            Console.WriteLine();
            WriteLineColor("  Failed tests:", ConsoleColor.Red);
            foreach (var f in failures)
                WriteLineColor($"    ✗ {f}", ConsoleColor.Red);
        }
        Console.WriteLine("\nPress Enter to continue...");
        Console.ReadLine();
        continue;
    }

    if (!int.TryParse(input, out var choice))
    {
        Console.WriteLine("Invalid choice. Please enter a number, 'a', 'r', or 'q'.");
        continue;
    }

    var selected = testMethods.FirstOrDefault(x => x.Index == choice);
    if (selected == null)
    {
        Console.WriteLine("Choice not found.");
        continue;
    }

    Console.WriteLine($"Running {selected.DeclaringType?.Name}.{selected.Method.Name}...");
    WriteSeparator();

    // Try to run via reflection for simple cases; otherwise run via 'dotnet test' with filter
    var methodParams = selected.Method.GetParameters();
    Type? declaringType = selected.DeclaringType;
    if (declaringType == null)
    {
        Console.WriteLine("Error: DeclaringType is null — cannot run test via reflection.");
        Console.WriteLine("\nPress Enter to continue...");
        Console.ReadLine();
        continue;
    }
    var hasParameterlessCtor = declaringType.GetConstructors().Any(c => c.GetParameters().Length == 0);
    if (methodParams.Length > 0 || (!selected.Method.IsStatic && !hasParameterlessCtor))
    {
        // Fall back to running this single test via 'dotnet test --filter FullyQualifiedName=...'
        try
        {
            Console.WriteLine("Test requires parameters or no parameterless constructor; running via 'dotnet test'...");
            var projectDir = System.IO.Path.GetDirectoryName(assemblyPath)!;
            var projectPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(projectDir, "..", "..", "..", "ORM.Tests.csproj"));
            var fqName = $"{declaringType.FullName}.{selected.Method.Name}";
            Console.WriteLine($"Running: dotnet test \"{projectPath}\" --filter \"FullyQualifiedName={fqName}\"");
            var psi = new ProcessStartInfo("dotnet", $"test \"{projectPath}\" --filter \"FullyQualifiedName={fqName}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            var p = Process.Start(psi);
            if (p != null)
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (!string.IsNullOrEmpty(stdout)) Console.WriteLine(stdout);
                if (!string.IsNullOrEmpty(stderr)) WriteLineColor(stderr, ConsoleColor.Yellow);
                WriteLineColor(p.ExitCode == 0 ? "PASS" : "FAIL", p.ExitCode == 0 ? ConsoleColor.Green : ConsoleColor.Red);
            }
        }
        catch (Exception ex)
        {
            WriteLineColor($"FAIL: {ex.GetType().Name}: {ex.Message}", ConsoleColor.Red);
        }
    }
    else
    {
        object? instance = null;
        try
        {
            instance = selected.Method.IsStatic ? null : Activator.CreateInstance(declaringType);
            if (instance == null && !selected.Method.IsStatic)
            {
                Console.WriteLine("Error: Activator.CreateInstance returned null.");
                Console.WriteLine("\nPress Enter to continue...");
                Console.ReadLine();
                continue;
            }

            // If the test class implements IAsyncLifetime, initialize it first
            if (instance is IAsyncLifetime asyncLifetime)
            {
                var initTask = asyncLifetime.InitializeAsync();
                if (initTask != null)
                    initTask.GetAwaiter().GetResult();
            }

            var result = selected.Method.Invoke(instance, null);

            // If the test method returns a Task, await it
            if (result is Task task)
            {
                task.GetAwaiter().GetResult();
            }

            WriteLineColor("PASS", ConsoleColor.Green);
        }
        catch (TargetInvocationException tie)
        {
            var innerEx = tie.InnerException;
            if (innerEx != null)
            {
                WriteLineColor($"FAIL: {innerEx.GetType().Name}: {innerEx.Message}", ConsoleColor.Red);
                Console.WriteLine(innerEx.StackTrace);
            }
            else
            {
                WriteLineColor($"FAIL: {tie.Message}", ConsoleColor.Red);
                Console.WriteLine(tie.StackTrace);
            }
        }
        catch (Exception ex)
        {
            WriteLineColor($"FAIL: {ex.GetType().Name}: {ex.Message}", ConsoleColor.Red);
            Console.WriteLine(ex.StackTrace);
        }
        finally
        {
            // Cleanup: call DisposeAsync if IAsyncLifetime, then dispose
            if (instance is IAsyncLifetime asyncLifetime)
            {
                try
                {
                    var disposeTask = asyncLifetime.DisposeAsync();
                    if (disposeTask != null)
                        disposeTask.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    WriteLineColor($"Warning: DisposeAsync threw: {ex.Message}", ConsoleColor.Yellow);
                }
            }
            else if (instance is IAsyncDisposable asyncDisposable)
            {
                try
                {
                    var disposeTask = asyncDisposable.DisposeAsync();
                    if (disposeTask != null)
                        disposeTask.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    WriteLineColor($"Warning: IAsyncDisposable.DisposeAsync threw: {ex.Message}", ConsoleColor.Yellow);
                }
            }
            else if (instance is IDisposable disposable)
            {
                try { disposable.Dispose(); }
                catch (Exception ex)
                {
                    WriteLineColor($"Warning: IDisposable.Dispose threw: {ex.Message}", ConsoleColor.Yellow);
                }
            }
        }
    }

    WriteSeparator();
    Console.WriteLine("\nPress Enter to continue...");
    Console.ReadLine();
}

Console.WriteLine("Exiting Test Runner.");

// --- Helper types (must be after top-level statements) ---
record TestInfo(int Index, MethodInfo Method, Type? DeclaringType);
