import { dotnet } from './_framework/dotnet.js'
// Console.WriteLine goes to console.log; the page also shows the exit code for the headless check
const { runMain } = await dotnet.create();
const code = await runMain();
document.getElementById('out').textContent = 'exit ' + code;
console.log('jolt-probe exit ' + code);
