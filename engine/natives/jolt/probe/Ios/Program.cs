// No UIApplication: the probe prints its 60 heights to stdout (simctl launch --console-pty shows them) and exits.
int code = Kettle.JoltProbe.FallingSphere.Run(System.Console.WriteLine);
System.Console.WriteLine($"jolt-probe exit {code}");
System.Console.Out.Flush();
return code;
