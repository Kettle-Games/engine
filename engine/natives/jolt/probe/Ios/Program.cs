// No UIApplication: the probe runs its 60 steps and exits. The lines go to stdout and to Documents/jolt-probe.txt in
// the app's data container, which ci-ios.sh reads back (simctl's console capture is unreliable without a terminal).
using System;
using System.IO;
using System.Text;

var log = new StringBuilder();
void Print(string line) { Console.WriteLine(line); log.AppendLine(line); }
int code = Kettle.JoltProbe.FallingSphere.Run(Print);
Print($"jolt-probe exit {code}");
string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
Directory.CreateDirectory(docs);
File.WriteAllText(Path.Combine(docs, "jolt-probe.txt"), log.ToString());
return code;
