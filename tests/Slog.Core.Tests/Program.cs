var failures = KeyFlow.InputChecks.Failures();
CorrectionChecks.Run(failures);
if (failures.Count == 0)
{
    Console.WriteLine("PASS corrections, suggestions, allocations, input source selection, macOS text injection, and Windows layout plans");
    return 0;
}

foreach (string failure in failures) Console.Error.WriteLine("FAIL " + failure);
return 1;
