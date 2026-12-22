using BenchmarkDotNet.Running;

var results = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args).ToArray();
return results.Length == 0 || results.Any(summary =>
    summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)) ? 1 : 0;
