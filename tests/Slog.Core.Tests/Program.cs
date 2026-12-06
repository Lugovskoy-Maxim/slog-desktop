var failures = KeyFlow.InputChecks.Failures();
if (failures.Count == 0)
{
    Console.WriteLine("PASS input source selection, macOS text injection, and Windows layout/replace plans");
    return 0;
}

foreach (string failure in failures) Console.Error.WriteLine("FAIL " + failure);
return 1;
