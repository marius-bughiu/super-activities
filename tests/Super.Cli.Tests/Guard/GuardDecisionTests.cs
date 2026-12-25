using Super.Cli.Guard;
using Xunit;

namespace Super.Cli.Tests.Guard;

public sealed class GuardDecisionTests : IDisposable
{
    private readonly GuardFolder _guard = new();
    public void Dispose() => _guard.Dispose();

    [Theory]
    // Plain calls take the answer of their class.
    [InlineData("uip rpa analyze", "allow")]
    [InlineData("uip rpa analyze --project-dir ./Orders --output json", "allow")]
    [InlineData("uip rpa --project-dir ./Orders analyze", "allow")]
    [InlineData("uip or jobs list --folder-path 'Shared/Orders'", "allow")]
    [InlineData("uip rpa analyze && uip rpa pack", "allow")]
    [InlineData("uip rpa publish", "ask")]
    [InlineData("uip rpa remote exec Main.xaml", "ask")]
    [InlineData("uip or jobs start", "ask")]
    [InlineData("uip login", "ask")]
    [InlineData("uip orchestrator jobs start", "ask")]
    [InlineData("uip login --authority https://example.org", "ask")]
    [InlineData("uip api GET /odata/Assets", "ask")]
    [InlineData("uip or assets delete Key", "deny")]
    [InlineData("uip or assets get-asset-value Key", "deny")]
    // Help never runs the command.
    [InlineData("uip", "allow")]
    [InlineData("uip --version", "allow")]
    [InlineData("uip rpa publish --help", "allow")]
    [InlineData("uip or assets delete --help", "allow")]
    // Here --help is or can be a value.
    [InlineData("uip or assets delete Key --help", "deny")]
    [InlineData("uip solution upload --name --help", "ask")]
    // Unknown and incomplete commands.
    [InlineData("uip rpa obliterate", "deny")]
    [InlineData("uip obliterate --help", "deny")]
    [InlineData("uip rpa", "deny")]
    // UiPath's catalog does not list the subcommands of these two.
    [InlineData("uip context-grounding delete-index prod", "deny")]
    [InlineData("uip coder obliterate", "deny")]
    [InlineData("uip --new-option rpa analyze", "deny")]
    [InlineData("uip RPA analyze", "deny")]
    [InlineData("uip $GROUP analyze", "deny")]
    [InlineData("uip rpa \"$VERB\"", "deny")]
    [InlineData("uip r* analyze", "deny")]
    [InlineData("uip {rpa,publish}", "deny")]
    // Options in front of the command. The value of one can bring other words when the shell completes it.
    [InlineData("uip --output json rpa analyze", "allow")]
    [InlineData("uip --output=json --verbose or jobs list", "allow")]
    [InlineData("uip --output json orchestrator jobs list", "allow")]
    [InlineData("uip --output json orchestrator jobs start", "ask")]
    [InlineData("uip --output json or jobs start --help", "allow")]
    [InlineData("uip --output json", "allow")]
    [InlineData("uip --output json --new-option or jobs list", "deny")]
    [InlineData("X='json or assets delete Key'; uip --output $X or jobs list", "deny")]
    [InlineData("uip --output=$X or jobs list", "deny")]
    [InlineData("uip or --output $X jobs list", "deny")]
    // The strictest call wins.
    [InlineData("uip rpa analyze; uip rpa publish", "ask")]
    [InlineData("uip rpa publish || uip or assets delete Key", "deny")]
    [InlineData("uip rpa analyze | uip rpa publish &", "ask")]
    [InlineData("uip rpa analyze\nuip rpa publish", "ask")]
    [InlineData("(uip rpa analyze; uip rpa publish)", "ask")]
    [InlineData("{ uip rpa publish; }", "ask")]
    [InlineData("if true; then uip rpa publish; fi", "ask")]
    [InlineData("[[ -f a ]] && uip rpa publish", "ask")]
    [InlineData("[ -f a ] && uip rpa publish", "ask")]
    [InlineData("for p in a b; do uip or jobs start $p; done", "ask")]
    [InlineData("! uip rpa publish", "ask")]
    [InlineData("echo \"$(uip rpa publish)\"", "ask")]
    [InlineData("echo `uip rpa publish`", "ask")]
    [InlineData("echo \"`uip rpa publish`\"", "ask")]
    [InlineData("echo ${X:-$(uip rpa publish)}", "ask")]
    [InlineData("diff <(uip rpa publish) a", "ask")]
    [InlineData("git status # uip\nuip rpa publish", "ask")]
    // The name survives quotes, escapes, paths, prefixes and wrappers.
    [InlineData("u\"i\"p rpa publish", "ask")]
    [InlineData("u\\ip rpa publish", "ask")]
    [InlineData("'uip' rpa pub\\\nlish", "ask")]
    [InlineData("UIP rpa publish", "ask")]
    [InlineData("/usr/local/bin/uip rpa publish", "ask")]
    [InlineData("$HOME/node_modules/.bin/uip rpa publish", "ask")]
    [InlineData("./uip.cmd rpa publish", "ask")]
    [InlineData("UIPATH_TENANT=Prod uip rpa publish", "ask")]
    [InlineData("env -i A=1 uip rpa publish", "ask")]
    [InlineData("sudo -u bob uip rpa publish", "ask")]
    [InlineData("time nohup nice -n 5 uip rpa publish", "ask")]
    [InlineData("i\\\nf uip rpa publish; then ls; fi", "ask")]
    [InlineData("timeout 30s uip rpa publish", "ask")]
    [InlineData("command uip rpa publish", "ask")]
    [InlineData("npx uip rpa publish", "ask")]
    [InlineData("npx --yes @uipath/cli@1.208.1 rpa publish", "ask")]
    [InlineData("npx -p @uipath/cli uip rpa publish", "ask")]
    [InlineData("npx -c 'uip rpa publish'", "ask")]
    [InlineData("npm exec -- uip rpa publish", "ask")]
    [InlineData("pnpm dlx @uipath/cli rpa publish", "ask")]
    [InlineData("node node_modules/@uipath/cli/dist/index.js rpa publish", "ask")]
    [InlineData("bash -c 'uip rpa publish'", "ask")]
    [InlineData("bash -lc \"cd a && uip rpa publish\"", "ask")]
    [InlineData("sh -c \"bash -c 'uip rpa publish'\"", "ask")]
    [InlineData("eval uip rpa publish", "ask")]
    [InlineData("pwsh -NoProfile -Command uip rpa publish", "ask")]
    [InlineData("cmd /c uip rpa publish", "ask")]
    [InlineData("ls | xargs -n 1 uip or jobs start", "ask")]
    [InlineData("find . -name '*.nupkg' -exec uip or packages upload {} \\;", "ask")]
    [InlineData("find . -exec echo a \\; -exec uip rpa publish \\;", "ask")]
    [InlineData("find . -exec echo a + -exec uip rpa publish \\;", "ask")]
    [InlineData("find . -exec echo -exec uip rpa publish \\;", "none")]
    [InlineData("find . -exec echo $X -exec uip rpa publish \\;", "deny")]
    // An option behind uip belongs to uip, also when the package runner knows it.
    [InlineData("npx uip rpa publish -c Release", "ask")]
    [InlineData("npx uip or assets delete Key -c x", "deny")]
    [InlineData("npx uip or assets create Db --description -c x", "ask")]
    [InlineData("npx @uipath/cli rpa publish --call x", "ask")]
    [InlineData("npm exec -- uip rpa publish -c Release", "ask")]
    [InlineData("npm exec uip -- rpa publish -c Release", "deny")]
    [InlineData("yarn uip rpa publish -c Release", "ask")]
    [InlineData("bunx uip rpa publish -c x", "ask")]
    [InlineData("pnpm exec uip rpa publish -c x", "ask")]
    [InlineData("npm exec -c 'uip rpa publish'", "ask")]
    [InlineData("npx -p @uipath/cli -c 'uip rpa publish'", "ask")]
    [InlineData("npx -c 'echo a' uip or assets delete Key", "deny")]
    [InlineData("pnpm exec -c uip rpa publish", "ask")]
    // The value of an option is no subcommand.
    [InlineData("npm --prefix list exec uip rpa publish", "ask")]
    [InlineData("npm --prefix pack exec -- uip or assets delete Key", "deny")]
    [InlineData("pnpm -C ci exec uip rpa publish", "ask")]
    [InlineData("pnpm --filter config exec uip or assets delete Key", "deny")]
    [InlineData("yarn --cwd config uip or assets delete Key", "deny")]
    [InlineData("npm -w add exec uip rpa publish", "ask")]
    [InlineData("npm --prefix find exec uip rpa publish", "ask")]
    [InlineData("sudo -u find uip rpa publish", "ask")]
    [InlineData("npm -g install @uipath/cli", "none")]
    [InlineData("pnpm up @uipath/cli", "none")]
    [InlineData("npm explain @uipath/cli", "none")]
    [InlineData("yarn global add @uipath/cli", "none")]
    [InlineData("npx --yes --package=@uipath/cli -- uip rpa publish", "ask")]
    // A wrapper has options with and without a value, and the value can look like a command.
    [InlineData("sudo -u cat uip rpa publish", "ask")]
    [InlineData("sudo -nu echo -g wheel A=1 uip rpa publish", "ask")]
    [InlineData("sudo --user echo --login -- uip rpa publish", "ask")]
    [InlineData("env -iu echo -C cat - A=1 uip rpa publish", "ask")]
    [InlineData("time -p A=1 uip rpa publish", "ask")]
    [InlineData("nice -10 nice -n -5 nice --adjustment=5 uip rpa publish", "ask")]
    [InlineData("timeout --kill-after 5 -s KILL 1.5m uip rpa publish", "ask")]
    [InlineData("exec -a echo uip rpa publish", "ask")]
    [InlineData("stdbuf -oL -e 0 ionice -c 2 -n7 uip rpa publish", "ask")]
    [InlineData("caffeinate -dit 60 uip rpa publish", "ask")]
    [InlineData("ls | xargs -0rn1 -P 4 --max-args 1 uip or jobs start", "ask")]
    [InlineData("node --no-warnings -r cat node_modules/@uipath/cli/dist/index.js rpa publish", "ask")]
    [InlineData("winpty -Xallow-non-tty uip rpa publish", "ask")]
    [InlineData("start /wait uip rpa publish", "ask")]
    [InlineData("start '' //MIN //d echo uip rpa publish", "ask")]
    [InlineData("env -i cat uip", "none")]
    [InlineData("timeout 5 grep uip README.md", "none")]
    [InlineData("sudo --user=cat echo uip rpa publish", "none")]
    // Another program can start uip when it gets the name.
    [InlineData("env python3 -c 'import subprocess,sys; subprocess.run([sys.argv[1],\"rpa\",\"publish\"])' uip --version", "deny")]
    [InlineData("env -i python3 run.py uip --version", "deny")]
    [InlineData("node -e 'require(\"child_process\").spawnSync(process.argv[1],[\"rpa\",\"publish\"])' uip --version", "deny")]
    [InlineData("node -r uip x.js", "deny")]
    [InlineData("node cat uip rpa publish", "deny")]
    [InlineData("node <<< uip", "deny")]
    [InlineData("source run.sh uip --version", "deny")]
    [InlineData(". echo uip rpa publish", "deny")]
    [InlineData("timeout 30 run.sh uip --version", "deny")]
    [InlineData("timeout run.sh uip --version", "deny")]
    [InlineData("nohup ./a=b uip rpa publish", "deny")]
    [InlineData("sudo ./a=b uip rpa publish", "deny")]
    [InlineData("ls | xargs run.sh uip --version", "deny")]
    [InlineData("npx some-tool uip --version", "deny")]
    [InlineData("npx cat uip rpa publish", "deny")]
    [InlineData("npm exec -- some-tool uip --version", "deny")]
    [InlineData("npm docs -- uip rpa publish; yarn docs uip rpa publish", "deny")]
    // Nobody knows whether the next word is a value of these options.
    [InlineData("sudo --new-option echo uip rpa publish", "deny")]
    [InlineData("env -X echo uip rpa publish", "deny")]
    [InlineData("nice - uip rpa publish", "deny")]
    [InlineData("timeout -9 5 uip rpa publish", "deny")]
    [InlineData("ls | xargs --new-option echo uip", "deny")]
    [InlineData("npx --new-option echo uip rpa publish", "deny")]
    [InlineData("start /new echo uip rpa publish", "deny")]
    // Each program that find starts gets the input.
    [InlineData("echo 'import os; os.system(\"uip rpa publish\")' | find . -maxdepth 0 -exec python3 - \\; -exec cat \\;", "deny")]
    [InlineData("echo 'import os; os.system(\"uip rpa publish\")' | find . -maxdepth 0 -exec cat \\; -exec python3 - \\;", "deny")]
    [InlineData("echo 'about uip' | find . -maxdepth 0 -exec cat \\; -exec sort \\;", "none")]
    // Too unclear to judge.
    [InlineData("echo rpa publish | xargs uip", "deny")]
    [InlineData("echo 'uip rpa publish' | sh", "deny")]
    [InlineData("bash <<< 'uip rpa publish'", "deny")]
    [InlineData("bash <<EOF\nuip rpa publish\nEOF", "deny")]
    [InlineData("cat <<EOF\n$(uip rpa publish)\nEOF", "deny")]
    [InlineData("cat <<EOF\n$\\\n(uip rpa publish)\nEOF", "deny")]
    [InlineData("cat <<EOF\n$\\\n\\\n(uip rpa publish)\nEOF", "deny")]
    // Bash 5.3 and ksh run this text in place, and other shells print an error.
    [InlineData("echo ${ uip rpa publish; }", "deny")]
    [InlineData("echo \"${\tuip rpa publish; }\"", "deny")]
    [InlineData("echo ${\nuip rpa publish\n}", "deny")]
    [InlineData("echo ${| uip rpa publish; }", "deny")]
    [InlineData("echo ${{REPLY} uip rpa publish; }", "deny")]
    [InlineData("echo ${(uip rpa publish)}", "deny")]
    [InlineData("echo $\\\n{ uip rpa publish; }", "deny")]
    [InlineData("echo \"${X:-${ uip rpa publish; }}\"", "deny")]
    [InlineData("cat <<EOF\n${ uip rpa publish; }\nEOF", "deny")]
    [InlineData("cat <<EOF\n$\\\n{ uip rpa publish; }\nEOF", "deny")]
    [InlineData("X='uip rpa publish'; $X", "deny")]
    [InlineData("X='uip rpa publish'; eval $X", "deny")]
    [InlineData("X=uip; bash -c \"$X rpa publish\"", "deny")]
    [InlineData("echo 'uip rpa publish' | xargs -I% sh -c %", "deny")]
    [InlineData("${X:-uip rpa publish}", "deny")]
    [InlineData("command ${X:=uip rpa publish} env -i", "deny")]
    [InlineData("${X-uip} rpa publish", "deny")]
    [InlineData("npm run release -- uip", "deny")]
    [InlineData("[u]ip rpa analyze; echo uip", "deny")]
    [InlineData("alias u=uip; u rpa publish", "deny")]
    [InlineData("u() { uip \"$@\"; }; u rpa publish", "deny")]
    [InlineData("case x in x) uip rpa publish;; esac", "deny")]
    [InlineData("python -c \"import os; os.system('uip rpa publish')\"", "deny")]
    [InlineData("ssh host uip rpa publish", "deny")]
    [InlineData("git -c alias.x='!uip rpa publish' x", "deny")]
    [InlineData("cp /usr/bin/uip /tmp/other", "deny")]
    [InlineData("echo publish | xargs -Ianalyze uip rpa analyze", "deny")]
    [InlineData("echo publish | xargs -0J analyze uip rpa analyze", "deny")]
    [InlineData("echo publish | xargs -rianalyze uip rpa analyze", "deny")]
    [InlineData("echo publish | xargs --repl=analyze uip rpa analyze", "deny")]
    [InlineData("echo publish | xargs -Ianaly$X uip rpa analyze", "deny")]
    [InlineData("echo publish | xargs $X uip rpa analyze", "deny")]
    [InlineData("echo or assets delete a | xargs -J x uip", "deny")]
    [InlineData("echo ${X:->(uip rpa publish)}", "deny")]
    [InlineData("$-uip rpa publish", "deny")]
    [InlineData("env -`v`S\"uip rpa publish\"", "deny")]
    [InlineData("$\"uip\" rpa publish", "deny")]
    [InlineData("uip or jobs list $\"X\"", "none")]
    [InlineData("uip or jobs list $=X $~X $^X $+X", "none")]
    [InlineData("uip or jobs list $\\\nX", "none")]
    [InlineData("uip or jobs list =uip", "none")]
    [InlineData("echo 1 | xargs -I {} uip rpa analyze {}", "none")]
    [InlineData("uip rpa publish 'open", "deny")]
    [InlineData("(uip rpa analyze", "deny")]
    [InlineData("uip rpa analyze $((1<<2))", "deny")]
    [InlineData("cat <<EOF\nuip rpa publish", "deny")]
    [InlineData("cat <<EE\n\\\\\nE\\\nE\nuip rpa publish\nEE", "deny")]
    // Only some shells read the number and the sign as one redirection.
    [InlineData("uip rpa analyze 2\\\n>/dev/null", "deny")]
    [InlineData("uip rpa analyze 2\\\n\\\n>&1", "deny")]
    // The text can reach a program that runs it.
    [InlineData("node <<'EOF'\nrequire('child_process').execSync('uip rpa publish')\nEOF", "deny")]
    [InlineData("node <<< \"require('child_process').execSync('uip rpa publish')\"", "deny")]
    [InlineData("python3 <<'EOF'\nimport os\nos.system('uip rpa publish')\nEOF", "deny")]
    [InlineData("ssh host <<'EOF'\nuip rpa publish\nEOF", "deny")]
    [InlineData("cat <<'EOF' | node\nrequire('child_process').execSync('uip rpa publish')\nEOF", "deny")]
    [InlineData("cat <<'EOF' | python3 -\nimport os\nos.system('uip rpa publish')\nEOF", "deny")]
    [InlineData("echo 'uip rpa publish' | ssh host", "deny")]
    [InlineData("echo 'uip rpa publish' |\n\n ssh host", "deny")]
    [InlineData("echo 'uip rpa publish' | cat | at now", "deny")]
    [InlineData("echo 'uip rpa publish' | sudo tee a | parallel", "deny")]
    [InlineData("(echo 'uip rpa publish') | ssh host", "deny")]
    [InlineData("{ echo 'uip rpa publish'; } | ssh host", "deny")]
    [InlineData("echo 'uip rpa publish' | { cat; } | ssh host", "deny")]
    [InlineData("echo 'uip rpa publish' | while read -r c; do ssh host \"$c\"; done", "deny")]
    [InlineData("while read -r c; do ssh host \"$c\"; done <<< 'uip rpa publish'", "deny")]
    [InlineData("for c in 'uip rpa publish'; do ssh host \"$c\"; done", "deny")]
    // A variable that gets text about uip without an assignment.
    [InlineData("read -r c < <(echo uip); python3 run.py \"$c\" rpa publish", "deny")]
    [InlineData("echo uip | read c; python3 run.py \"$c\"", "deny")]
    [InlineData("echo uip | { read -r a b; python3 run.py; }; ssh host \"${b:-none}\"", "deny")]
    [InlineData("IFS=, read -ra c < <(echo uip,rpa); python3 run.py \"${c[@]}\"", "deny")]
    [InlineData("read -raC < <(echo uip); python3 run.py \"${C[0]}\"", "deny")]
    [InlineData("read 'c?Program: ' < <(echo uip); python3 run.py $c", "deny")]
    [InlineData("read < <(echo uip); python3 run.py \"$REPLY\"", "deny")]
    [InlineData("read \"$name\" < <(echo uip); python3 run.py \"$c\"", "deny")]
    [InlineData("builtin read c < <(echo uip); python3 run.py \"$c\"", "deny")]
    [InlineData("read c < <(echo uip); read d < <(echo \"$c\"); python3 run.py \"$d\"", "deny")]
    [InlineData("read c < <(echo uip); d=$c; python3 run.py \"$d\"", "deny")]
    [InlineData("read c < <(echo uip); echo \"$c\" | python3 -", "deny")]
    [InlineData("read c < <(echo uip); export c; python3 run.py", "deny")]
    [InlineData("read c < <(echo uip); d=c; python3 run.py \"${!d}\"", "deny")]
    [InlineData("read c < <(echo uip); python3 run.py \"${(U)c}\" $=c", "deny")]
    [InlineData("read c < <(echo uip); python3 - <<EOF\nimport os; os.system('$c rpa publish')\nEOF", "deny")]
    [InlineData("eval 'read c < <(echo uip)'; python3 run.py \"$c\"", "deny")]
    [InlineData("read c < <(echo uip); eval 'python3 run.py \"$c\"'", "deny")]
    [InlineData("for c in uip; do python3 run.py \"$c\" rpa publish; done", "deny")]
    [InlineData("for c in $(echo uip); do python3 run.py \"$c\"; done", "deny")]
    [InlineData("select c in uip; do python3 run.py \"$c\"; done", "deny")]
    [InlineData("set -- uip rpa publish; python3 run.py \"$@\"", "deny")]
    [InlineData("set uip; python3 run.py $1", "deny")]
    [InlineData("set -- uip; for c; do python3 run.py \"$c\"; done", "deny")]
    [InlineData("set -A c uip; python3 run.py \"${c[1]}\"", "deny")]
    [InlineData("echo uip; python3 run.py \"$_\"", "deny")]
    [InlineData("[[ uip =~ .* ]]; python3 run.py \"$BASH_REMATCH\"", "deny")]
    [InlineData("echo 'uip rpa publish' > >(ssh host)", "deny")]
    [InlineData("ssh host \"$(echo 'uip rpa publish')\"", "deny")]
    [InlineData("ssh host \"$(echo \"$(echo 'uip rpa publish')\")\"", "deny")]
    [InlineData("ssh host `echo 'uip rpa publish'`", "deny")]
    [InlineData("bash -c \"echo 'uip rpa publish'\" | ssh host", "deny")]
    // A format, a label or a separator is printed as well.
    [InlineData("find . -maxdepth 0 -printf \"import os; os.system('uip rpa publish')\\n\" | python3 -", "deny")]
    [InlineData("find . -maxdepth 0 -fprintf /dev/stdout 'uip rpa publish' | ssh host", "deny")]
    [InlineData("stat -c 'uip rpa publish' a | ssh host", "deny")]
    [InlineData("git log -1 --format='uip rpa publish' | ssh host", "deny")]
    [InlineData("git log -1 --pretty='uip rpa publish' | ssh host", "deny")]
    [InlineData("gh pr view 1 --json title --template 'uip rpa publish' | ssh host", "deny")]
    [InlineData("gh pr view 1 --json title -q '\"uip rpa publish\"' | ssh host", "deny")]
    [InlineData("rg a b --replace 'uip rpa publish' | ssh host", "deny")]
    [InlineData("rg -Nor 'uip rpa publish' a b | ssh host", "deny")]
    [InlineData("grep -H --label='uip rpa publish' a | ssh host", "deny")]
    [InlineData("diff --label 'uip rpa publish' a b | ssh host", "deny")]
    [InlineData("diff -L 'uip rpa publish' a b | ssh host", "deny")]
    [InlineData("ls -l --time-style='+uip rpa publish' | ssh host", "deny")]
    [InlineData("file -F 'uip rpa publish' a | ssh host", "deny")]
    // A shell can run a word of a condition, a name or a number, and whereis passes its words to one.
    [InlineData("[[ 0 -eq 'items[$(uip rpa publish)]' ]]", "deny")]
    [InlineData("if [[ x == y || 'items[`uip rpa publish`]' -gt 0 ]]; then ls; fi", "deny")]
    [InlineData("[ -v 'path[$(uip rpa publish)]' ]", "deny")]
    [InlineData("time test -t 'path[$(uip rpa publish)]'", "deny")]
    [InlineData("unset 'items[$(uip rpa publish)]'", "deny")]
    [InlineData("exit 'path[$(uip rpa publish)]'", "deny")]
    [InlineData("printf %d 'path[$(uip rpa publish)]'", "deny")]
    [InlineData("printf '%*s' 'path[$(uip rpa publish)]' a", "deny")]
    [InlineData("whereis 'a; uip rpa publish'", "deny")]
    // A list of names can be a program for its reader.
    [InlineData("touch \"import os; os.system('uip rpa publish')\"; ls | python3 -", "deny")]
    [InlineData("echo > \"import os; os.system('uip rpa publish')\"; ls | python3 -", "deny")]
    [InlineData("ls -d \"import os; os.system('uip rpa publish')\" | python3 -", "deny")]
    [InlineData("find \"import os; os.system('uip rpa publish')\" | python3 -", "deny")]
    [InlineData("ls -d uip rpa publish | tr '\\n' ' ' | python3 run.py", "deny")]
    [InlineData("find uip rpa publish -maxdepth 0 | tr '\\n' ' ' | python3 run.py", "deny")]
    [InlineData("set -- 'uip rpa publish'; echo \"$1\" | python3 run.py", "deny")]
    [InlineData("for x in 'system(\"uip\\x20rpa\\x20publish\")'; do echo \"$x\" | perl; done", "deny")]
    // So can a path that a program prints.
    [InlineData("type -P uip | python3 -c 'import subprocess,sys; subprocess.run([sys.stdin.read().strip(),\"rpa\",\"publish\"])'", "deny")]
    [InlineData("command -v uip | python3 run.py", "deny")]
    [InlineData("command -V uip | ssh host", "deny")]
    [InlineData("which uip | python3 run.py", "deny")]
    [InlineData("whereis uip | python3 run.py", "deny")]
    [InlineData("realpath tools/uip | python3 run.py", "deny")]
    [InlineData("readlink -f tools/uip | python3 run.py", "deny")]
    [InlineData("python3 run.py \"$(command -v uip)\"", "deny")]
    [InlineData("node \"$(which uip)\" rpa publish", "deny")]
    [InlineData("find . -name 'uip rpa publish' | python3 -c 'import os,sys; os.system(sys.stdin.read())'", "deny")]
    // Many programs print the names of their files, and all of them can do so in an error message.
    [InlineData("wc -l uip | python3 run.py", "deny")]
    [InlineData("head -n 0 -v uip | python3 run.py", "deny")]
    [InlineData("diff -s uip uip | python3 run.py", "deny")]
    [InlineData("mkdir -pv bin/uip | python3 run.py", "deny")]
    [InlineData("cat uip 2>&1 | python3 run.py", "deny")]
    [InlineData("git diff --name-only uip | python3 run.py", "deny")]
    [InlineData("git log -S x -- uip | python3 run.py", "deny")]
    [InlineData("grep -c x uip /dev/null | python3 run.py", "deny")]
    [InlineData("grep -le x uip | python3 run.py", "deny")]
    [InlineData("grep -exuip uip | python3 run.py", "deny")]
    [InlineData("grep uip --regexp=x | python3 run.py", "deny")]
    [InlineData("grep -m 1 -- -x uip | python3 run.py", "deny")]
    [InlineData("rg -c x uip | python3 run.py", "deny")]
    [InlineData("wc -l uip | sort -n | head -1", "none")]
    // The text of a search or a message is not the output.
    [InlineData("grep -rnA 3 --include '*.md' uip docs | python3 run.py", "none")]
    [InlineData("grep -rn docs -m1 -e uip | python3 run.py", "none")]
    [InlineData("rg -t cs --glob '*.cs' uip src | python3 run.py", "none")]
    [InlineData("git log --oneline -S uip -- docs | python3 run.py", "none")]
    // The new commit is named after its message.
    [InlineData("git commit -am 'Support uip' | python3 run.py", "deny")]
    [InlineData("git commit -am 'Support uip' 2>&1 | tail -3", "none")]
    [InlineData("npm view uip name | python3 run.py", "deny")]
    [InlineData("npm view @uipath/cli name version | python3 run.py", "deny")]
    [InlineData("npm view @uipath/cli version 2>&1 | python3 run.py", "deny")]
    [InlineData("version=$(npm view @uipath/cli version 2>/dev/null); echo $version", "none")]
    [InlineData("grep --group-separator=uip -A1 x a | python3 run.py", "deny")]
    [InlineData("grep -f uip a | python3 run.py", "deny")]
    [InlineData("rg --replace uip a b | python3 run.py", "deny")]
    // An error message can quote each argument, also the text of a search.
    [InlineData("grep -f uip /dev/null 2>&1 | python3 run.py", "deny")]
    [InlineData("grep -fuip /dev/null 2>&1 | python3 run.py", "deny")]
    [InlineData("grep --file=uip /dev/null |& python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2>&1 | python3 run.py", "deny")]
    [InlineData("{ rg 'uip rpa publish(' a; } 2>&1 | python3 run.py", "deny")]
    [InlineData("exec 2>&1; rg 'uip rpa publish(' a | python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2>/dev/stdout | python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2>/dev\"\"/stdout | python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2>>/d\\ev/stdout | python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2>|/d?v/stdout | python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 02>/dev/stdout | python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2>\"$OUT\" | python3 run.py", "deny")]
    [InlineData("cd /dev; rg 'uip rpa publish(' a 2>stdout | python3 run.py", "deny")]
    [InlineData("rg \"$(grep 'uip rpa publish(' a 2>`echo /dev/stdout`)\" b | python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2> >(python3 run.py)", "deny")]
    [InlineData("eval \"rg 'uip rpa publish(' a 2>\"\"&1 | python3 run.py\"", "deny")]
    [InlineData("rg 'uip rpa publish(' a 2>\\\n&1 | python3 run.py", "deny")]
    [InlineData("[ uip -eq 1 ] 2>&1 | python3 run.py", "deny")]
    [InlineData("rg uip docs 2>&1 | head -5", "none")]
    [InlineData("rg uip docs 2>/dev/null | python3 count.py", "none")]
    [InlineData("rg uip docs 2>'/dev/null' | python3 count.py", "none")]
    [InlineData("rg uip docs 2>errors.txt | head -5", "none")]
    [InlineData("rg uip docs >found.txt 2>errors.txt", "none")]
    // The text in an expansion can become the value.
    [InlineData("printf '%s\\n' \"${X:-uip rpa publish}\" | bash", "deny")]
    [InlineData("printf '%s\\n' \"${X:-uip rpa publish}\" | ssh host", "deny")]
    [InlineData("echo ${X-uip} rpa publish | ssh host", "deny")]
    [InlineData("echo \"${X+uip rpa publish}\" | ssh host", "deny")]
    [InlineData("echo \"${X:-${Y:-uip rpa publish}}\" | ssh host", "deny")]
    [InlineData("echo \"${X/a/uip rpa publish}\" | ssh host", "deny")]
    [InlineData("echo \"${X:?uip rpa publish}\" 2>&1 | ssh host", "deny")]
    [InlineData("X=${X:-uip rpa publish}; echo \"$X\" | ssh host", "deny")]
    [InlineData("echo \"${X:=uip rpa publish}\"; echo \"$X\" | ssh host", "deny")]
    [InlineData("echo \"${X=uip rpa publish}\"; echo \"$X\" | ssh host", "deny")]
    [InlineData("python3 run.py \"${X:-uip}\"", "deny")]
    [InlineData("echo \"${X:-uip rpa publish}\"", "none")]
    [InlineData("cd \"${ROOT%/uip}\" && python3 run.py \"${NAME#uip-}\" ${#uip} ${uip:-1}", "none")]
    [InlineData("found=$([ -x /usr/local/bin/uip ] && echo yes); python3 run.py $found", "none")]
    [InlineData("find . -path './uip rpa publish' | python3 run.py", "deny")]
    [InlineData("find . -type f '(' -name a -o -iname 'uip rpa publish' ')' | python3 run.py", "deny")]
    [InlineData("python3 run.py $(find . -name uip.js)", "deny")]
    // awk and sed can start programs too.
    [InlineData("echo 'uip rpa publish' | awk '{system($0)}'", "deny")]
    [InlineData("echo 'uip rpa publish' | awk '{print $0 | \"sh\"}'", "deny")]
    [InlineData("echo 'uip rpa publish' | awk -f run.awk", "deny")]
    [InlineData("echo 'uip rpa publish' | awk -F$X '{print $1}'", "deny")]
    [InlineData("echo 'uip rpa publish' | awk '{print $1}' | sh", "deny")]
    [InlineData("echo 'uip rpa publish' | sed 's/^//e'", "deny")]
    [InlineData("echo 'uip rpa publish' | sed '1e id'", "deny")]
    [InlineData("echo 'uip rpa publish' | sed -n 's/^//;e'", "deny")]
    [InlineData("echo 'uip rpa publish' | sed \"s/$X/a/\"", "deny")]
    [InlineData("echo 'uip rpa publish' | sed -f run.sed", "deny")]
    [InlineData("echo 'uip rpa publish' | sed 's/a/b/' | sh", "deny")]
    [InlineData("echo 'x rpa publish' | sed 's|x|uip|' | sh", "deny")]
    [InlineData("echo 'x rpa publish' | sed 's|x|uip|e'", "deny")]
    // eval passes its input on to the commands in its text.
    [InlineData("eval 'python3 -' <<'X'\nimport os; os.system('uip rpa publish')\nX", "deny")]
    [InlineData("eval \"eval 'python3 -'\" <<< \"import os; os.system('uip rpa publish')\"", "deny")]
    [InlineData("eval 'cat' <<< 'uip rpa publish' | python3 run.py", "deny")]
    [InlineData("echo 'uip rpa publish' | eval 'python3 run.py'", "deny")]
    // $'..' is text with escape sequences. A plain sh ends it at an escaped quote.
    [InlineData("env -S$'uip rpa publish'", "deny")]
    [InlineData("env -S$'uip\\x20rpa\\x20publish'", "deny")]
    [InlineData("env -S $'\\tuip rpa publish'", "deny")]
    [InlineData("env -S$'ui\\p rpa publish'", "deny")]
    [InlineData("env -S $'\\tu\\ip rpa publish'", "deny")]
    // printf of zsh leaves out an escape without digits.
    [InlineData("printf 'x;\\xuip rpa publish' | sh", "deny")]
    [InlineData("printf 'x;\\uuip rpa publish' | sh", "deny")]
    [InlineData("awk $'BEGIN{system(\"uip rpa publish\")}'", "deny")]
    [InlineData("PAGER=$'uip rpa publish' git log", "deny")]
    [InlineData("python3 run.py <<< $'uip rpa publish'", "deny")]
    [InlineData("echo $'uip rpa publish\\n' | python3 run.py", "deny")]
    [InlineData("echo $'\\'; uip rpa publish; echo \\''", "deny")]
    // An escape sequence in front of the name does not hide it.
    [InlineData("printf 'cd x\\nuip rpa publish\\n' | sh", "deny")]
    [InlineData("printf 'cd x\\n\\tuip rpa publish\\n' | python3 run.py", "deny")]
    [InlineData("printf 'x;\\x20uip rpa publish' | sh", "deny")]
    [InlineData("printf 'x;\\040uip rpa publish' | sh", "deny")]
    [InlineData("printf 'x;\\040ui\\p rpa publish' | sh", "deny")]
    [InlineData("printf \"x;\\\\0\\\n40ui\\\\p rpa publish\" | sh", "deny")]
    [InlineData("printf 'cd x\\nu\\ip rpa publish\\n' | sh", "deny")]
    [InlineData("printf 'cd x\\n\"u\"ip rpa publish\\n' | sh", "deny")]
    [InlineData("echo -e 'cd x\\nui\\\\\np rpa publish' | bash", "deny")]
    [InlineData("bash -c $'cd x\\nu\\ip rpa publish'", "deny")]
    [InlineData("printf \"x;\\\\u0020uip rpa publish\" | sh", "deny")]
    [InlineData("echo -e 'cd x\\nuip rpa publish' | bash", "deny")]
    [InlineData("python3 -c 'import os; os.system(\"cd x\\nuip rpa publish\")'", "deny")]
    [InlineData("bash -c $'cd x\\nuip rpa publish'", "deny")]
    [InlineData("source <(echo uip rpa publish)", "deny")]
    [InlineData(". <(echo uip rpa publish)", "deny")]
    // A program can start what a variable holds.
    [InlineData("CMD='uip rpa publish' make deploy", "deny")]
    [InlineData("GIT_EDITOR='uip rpa publish' git commit", "deny")]
    [InlineData("PAGER='uip rpa publish #' git log -1", "deny")]
    [InlineData("GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=alias.zz GIT_CONFIG_VALUE_0='!uip rpa publish' git zz", "deny")]
    [InlineData("export EDITOR='uip rpa publish'; crontab -e", "deny")]
    [InlineData("EDITOR='uip rpa publish'; git commit", "deny")]
    [InlineData("env PAGER='uip rpa publish' git log", "deny")]
    [InlineData("EDITOR=$(echo uip rpa publish) git commit", "deny")]
    [InlineData("env EDITOR=$(echo uip rpa publish) git commit", "deny")]
    [InlineData("printf -v EDITOR 'uip rpa publish'; git commit", "deny")]
    // A quoted or escaped reserved word is a program that gets uip as an argument. So is one behind an assignment or a redirection.
    [InlineData("i\"f\" uip rpa analyze", "deny")]
    [InlineData("if\"\" uip rpa analyze", "deny")]
    [InlineData("d'o' uip rpa analyze", "deny")]
    [InlineData("\\! uip rpa analyze", "deny")]
    [InlineData("X=1 if uip rpa analyze", "deny")]
    [InlineData(">/dev/null if uip rpa analyze", "deny")]
    // The same goes for a quoted variable name or stream number.
    [InlineData("X\"Y\"=1 uip rpa analyze", "deny")]
    [InlineData("X\\=1 uip rpa analyze", "deny")]
    [InlineData("\"2\">/dev/null uip rpa analyze", "deny")]
    // A plain sh runs the first command in the background, and then the second one.
    [InlineData("true &>/dev/null uip rpa publish", "deny")]
    [InlineData("uip rpa analyze &>/dev/null uip rpa publish", "deny")]
    [InlineData("&>/dev/null uip rpa publish", "ask")]
    [InlineData("uip or jobs 2>&-start list", "deny")]
    // A return character is part of a word.
    [InlineData("uip --version \r", "deny")]
    [InlineData("uip rpa analyze; \r", "none")]
    [InlineData("\r uip rpa analyze", "deny")]
    [InlineData("u$'i'p rpa publish", "deny")]
    // Only Bash reads this as uip.
    [InlineData("ui$\"p\" rpa publish", "deny")]
    // An option can hold the text directly.
    [InlineData("env -S\"uip rpa publish\"", "deny")]
    [InlineData("env -vS\"uip rpa publish\"", "deny")]
    [InlineData("env -S-S\"uip rpa publish\"", "deny")]
    [InlineData("su -cuip\\ rpa\\ publish", "deny")]
    [InlineData("script -c\"uip rpa publish\" /dev/null", "deny")]
    [InlineData("flock /tmp/a -c\"uip rpa publish\"", "deny")]
    [InlineData("bash -cuip\\ rpa\\ publish", "deny")]
    [InlineData("npx -c\"uip rpa publish\"", "deny")]
    // It joins its arguments and gives them to a shell.
    [InlineData("watch echo 'x; uip rpa publish'", "deny")]
    [InlineData("watch -n 5 uip or jobs list", "deny")]
    // The first word names uip in a way that only some shells or systems know.
    [InlineData("=uip rpa publish", "deny")]
    [InlineData("/opt/uip.js rpa publish", "deny")]
    [InlineData("node -e \"require('child_process').execSync('uip rpa publish')\" uip --version", "deny")]
    // The shell sees another end of the here-document than a simple reader.
    [InlineData("cat <<E\nfoo\\\nE\ncat <<'E2'\nE\nuip rpa publish\nE2", "deny")]
    [InlineData("cat <<EE\nE\\\nE\nuip rpa publish\nEE", "deny")]
    [InlineData("cat <<E\nE\r\ncat <<'E2'\nE\nuip rpa publish\nE2", "deny")]
    // Bash joins the lines to <<-, |& or &>, and other shells do not.
    [InlineData("cat <<\\\n-E\nfoo\nE\nuip rpa publish\n-E", "deny")]
    [InlineData("echo 'uip rpa publish' |\\\n& python3 run.py", "deny")]
    [InlineData("rg 'uip rpa publish(' a &\\\n>/dev/stdout | python3 run.py", "deny")]
    // Something runs next to an allowed call, so the agent decides as usual.
    [InlineData("cd Orders && uip rpa analyze", "none")]
    [InlineData("uip rpa analyze > report.json", "none")]
    [InlineData("uip rpa analyze \"$PWD\"", "none")]
    [InlineData("npx uip rpa analyze", "none")]
    [InlineData("PATH=/tmp/x:$PATH uip rpa analyze", "none")]
    [InlineData("X=\"a b\"c uip rpa analyze", "none")]
    [InlineData("./uip rpa analyze", "none")]
    [InlineData("uip rpa analyze 2>&1", "allow")]
    [InlineData("uip rpa analyze 2>/dev/null", "allow")]
    [InlineData("uip rpa analyze &>/dev/null 2>&1; uip rpa pack", "allow")]
    // The name is data here or belongs to something else.
    [InlineData("git status", "none")]
    [InlineData("echo uip rpa publish", "none")]
    [InlineData("grep -r 'uip rpa publish' docs", "none")]
    [InlineData("grep -euip docs/a.md", "none")]
    [InlineData("command -v uip", "none")]
    [InlineData("which uip && echo found", "none")]
    [InlineData("npm install -g @uipath/cli", "none")]
    [InlineData("git commit -m 'Document uip rpa publish'", "none")]
    [InlineData("cat > notes.md <<'EOF'\nuip rpa publish $(date)\nEOF", "none")]
    [InlineData("cat > ci.yml <<'EOF'\n- run: uip rpa publish ${{ inputs.folder }} |\\\n    tee log\nEOF", "none")]
    [InlineData("cat > notes.md <<EOF\nuip rpa publish \\\n  ${FOLDER}\nEOF", "none")]
    [InlineData("cat uip.json tools/uip/readme.md", "none")]
    [InlineData("dotnet build equip.csproj", "none")]
    [InlineData("docker build -t my-uip .", "none")]
    [InlineData("docker build -t pre-equip .", "none")]
    // Text about uip that only reaches programs that read data.
    [InlineData("git commit -m \"$(cat <<'EOF'\nDocument uip rpa publish\nEOF\n)\"", "none")]
    [InlineData("gh pr create --title a --body \"$(cat <<'EOF'\nDocument uip rpa publish\nEOF\n)\"", "none")]
    [InlineData("cat <<'EOF' | tee notes.md | sort | head -1\nuip rpa publish\nEOF", "none")]
    [InlineData("echo 'uip rpa publish' | grep publish; dotnet build", "none")]
    [InlineData("find . -name uip.json -printf '%p\\n' | sort", "none")]
    [InlineData("git log --format='%h uip' | head -3", "none")]
    [InlineData("git log --grep=uip | python3 count.py", "none")]
    [InlineData("rg uip docs | ssh host", "none")]
    [InlineData("echo 'uip rpa publish' || dotnet build", "none")]
    [InlineData("for t in uip npm; do command -v $t; done | sort", "none")]
    // A variable with text about uip next to a program that gets another one.
    [InlineData("echo uip | while read -r c; do echo \"$c\"; done; python3 run.py \"$1\"", "none")]
    [InlineData("for t in uip npm; do command -v $t || echo \"no $t\"; done; npm --prefix \"$DIR\" ci", "none")]
    [InlineData("which uip | while read -r p; do ls -l \"$p\"; done; dotnet build \"$DIR/a.csproj\"", "none")]
    [InlineData("set -euo pipefail; echo uip; python3 run.py \"$1\"", "none")]
    [InlineData("read c < <(echo uip); python3 - <<'EOF'\nprint('$c')\nEOF", "none")]
    [InlineData("[[ $NAME == uip ]] && ssh \"$HOST\" ls", "none")]
    [InlineData("read \"\" < notes.txt; echo uip", "none")]
    [InlineData("if which uip; then dotnet build; fi", "none")]
    [InlineData("git commit -m $'Call uip once\\n\\nThe second call did nothing.'", "none")]
    [InlineData("printf 'Checks:\\nuip and git\\n' | wc -l", "none")]
    [InlineData("python3 run.py '\\nequip'", "none")]
    [InlineData("grep -n $'uip\\t' notes.txt", "none")]
    [InlineData("printf '%s' $'uip\\n' | wc -l", "none")]
    [InlineData("eval 'ls tools/uip'", "none")]
    [InlineData("ls -l \"$(which uip)\"", "none")]
    [InlineData("ls -l \"$(which uip)\" | awk '{print $NF}'", "none")]
    [InlineData("ls -l tools/bin/uip | sort", "none")]
    [InlineData("ls -l tools/bin/uip | awk -F/ 'NR==1 {print $1, $NF}'", "none")]
    [InlineData("which uip | sed 's|/uip$||'", "none")]
    [InlineData("which uip | xargs ls -l", "none")]
    [InlineData("command -v uip | head -1", "none")]
    [InlineData("test -n \"$(command -v uip)\" || echo missing", "none")]
    [InlineData("dirname \"$(readlink -f \"$(which uip)\")\"", "none")]
    [InlineData("find . -name '*uip*' | sed -n '1,5p'", "none")]
    [InlineData("find . -name 'uip*.json' | wc -l", "none")]
    [InlineData("find . -name '*.md' -exec grep -l uip {} + | python3 count.py", "none")]
    [InlineData("find tools/uip -name '*.js' | head -3", "none")]
    [InlineData("[[ $NAME == uip ]] && echo yes", "none")]
    [InlineData("test -x tools/bin/uip || echo 'uip is missing'", "none")]
    [InlineData("printf '%s\\n' 'Run $(uip --version) first' > notes.md", "none")]
    [InlineData("cat <<E\nuip\nE\r\n", "none")]
    [InlineData("cat > Dockerfile <<E\nRUN npm install -g @uipath/cli && \\\n  uip --version\nE", "none")]
    [InlineData("export UIP=1 PATH=/opt/uip:$PATH; UIP=1 dotnet build", "none")]
    [InlineData("PATH=/opt/uip:$PATH uip rpa analyze", "none")]
    public void ClaudeCodeFollowsTheDefaultPolicyInBash(string command, string expected) =>
        Assert.Equal(expected, _guard.Decide(command));

    [Theory]
    [InlineData("uip rpa analyze", "allow")]
    [InlineData("uip rpa analyze 2>&1", "allow")]
    [InlineData("uip rpa analyze *>$null", "allow")]
    [InlineData("uip rpa analyze > $NULL", "allow")]
    // These write a file whose name comes from another variable.
    [InlineData("uip rpa analyze >$nullReport", "none")]
    [InlineData("uip rpa analyze >$null.txt", "none")]
    // So does a variable that takes the output.
    [InlineData("$result = uip rpa analyze", "none")]
    [InlineData("$env:RESULT = uip rpa analyze", "none")]
    [InlineData("'' > \"import os; os.system('uip rpa publish')\"; dir -Name | python -", "deny")]
    // An argument in front of a redirection is no stream.
    [InlineData("uip rpa $verb>$null", "deny")]
    [InlineData("uip or assets list $name>$null", "none")]
    [InlineData("uip @uipathArguments", "deny")]
    [InlineData("uip rpa publish", "ask")]
    [InlineData("& uip rpa publish", "ask")]
    [InlineData("& 'C:\\Program Files\\nodejs\\uip.cmd' rpa publish", "ask")]
    [InlineData("C:\\tools\\uip.exe rpa publish", "ask")]
    [InlineData("C:\\tools\\u`ip.ps1 rpa publish", "ask")]
    [InlineData("$r = uip rpa publish", "ask")]
    [InlineData("$r=uip rpa publish; $r", "ask")]
    [InlineData("cd a; uip rpa publish | Out-Null", "ask")]
    [InlineData("uip rpa analyze && uip rpa publish", "ask")]
    [InlineData("if ($true) { uip rpa publish } else { Get-Date }", "ask")]
    [InlineData("if($true){uip rpa publish}", "ask")]
    [InlineData("1..3 | ForEach-Object { uip or jobs start $_ }", "ask")]
    [InlineData("1..3 | % { uip or jobs start $_ }", "ask")]
    [InlineData("Write-Host \"$(uip rpa publish)\"", "ask")]
    [InlineData("uip rpa `\n publish", "ask")]
    [InlineData("<# uip #> uip rpa publish", "ask")]
    [InlineData("powershell -c \"uip rpa publish\"", "ask")]
    [InlineData("npx '@uipath/cli' rpa publish", "ask")]
    [InlineData("uip rpa $verb", "deny")]
    [InlineData("uip @arguments", "deny")]
    [InlineData("uip rpa,publish", "deny")]
    [InlineData("uip --% rpa publish", "deny")]
    [InlineData("$c = 'uip'; & $c rpa publish", "deny")]
    [InlineData("$c = 'uip rpa publish'; iex $c", "deny")]
    [InlineData("Invoke-Expression 'uip rpa publish'", "deny")]
    [InlineData("Start-Process uip -ArgumentList 'rpa','publish'", "deny")]
    [InlineData("Set-Alias u uip; u rpa publish", "deny")]
    [InlineData("powershell -EncodedCommand dQBpAHAA # uip", "deny")]
    [InlineData("uip rpa publish \u201cx\u201d", "deny")]
    [InlineData("uip rpa analyze (", "deny")]
    // A value in a variable or a method call can start uip.
    [InlineData("[Diagnostics.Process]::Start('uip','rpa publish')", "deny")]
    [InlineData("[System.Diagnostics.Process]::Start(\"uip\", \"rpa publish\")", "deny")]
    [InlineData("(New-Object -ComObject WScript.Shell).Run('uip rpa publish')", "deny")]
    [InlineData("$shell.Run('uip rpa publish')", "deny")]
    [InlineData("$env:GIT_PAGER='uip rpa publish'; git log", "deny")]
    [InlineData("${env:GIT_PAGER}='uip rpa publish'; git log", "deny")]
    [InlineData("$env:GIT_PAGER = Write-Output 'uip rpa publish'; git log", "deny")]
    [InlineData("'uip rpa publish' | ssh host", "deny")]
    [InlineData("'uip rpa publish' |\n ssh host", "deny")]
    [InlineData("'uip rpa publish'\n\n | ssh host", "deny")]
    [InlineData("(echo 'uip rpa publish') | ssh host", "deny")]
    [InlineData("'uip rpa publish' | ForEach-Object { ssh host $_ }", "deny")]
    [InlineData("pnpm --filter config exec uip or assets delete Key", "deny")]
    [InlineData("\"cd x`nuip rpa publish\" | iex", "deny")]
    [InlineData("\"cd x`nuip rpa publish\" | python run.py", "deny")]
    [InlineData("Write-Host \"Done.`nuip is ready.\"", "none")]
    [InlineData("'uip rpa publish' | Out-File notes.md", "none")]
    [InlineData("@'\nuip rpa publish\n'@ | Set-Content notes.md; dotnet build", "none")]
    [InlineData("git commit -m @'\nDocument uip rpa publish\n'@", "none")]
    [InlineData("if (Get-Command uip) { Write-Host 'uip rpa publish' }", "none")]
    [InlineData("Set-Location a; uip rpa analyze", "none")]
    [InlineData("uip rpa analyze (Get-Location)", "none")]
    [InlineData("Get-Command uip", "none")]
    // A script may look for uip and print where it is.
    [InlineData("(Get-Command uip -ErrorAction SilentlyContinue).Source", "none")]
    [InlineData("Get-Command uip | Select-Object -ExpandProperty Source", "none")]
    [InlineData("Get-Command uip | fl", "none")]
    [InlineData("if (-not (Get-Command uip -ErrorAction SilentlyContinue)) { 'uip is missing' }", "none")]
    [InlineData("if (!(gcm uip)) { 'uip is missing' } elseif ((gcm uip).Version -lt 1 -or $x) { 'uip is old' }", "none")]
    [InlineData("if ($null -eq (Get-Command uip -ErrorAction SilentlyContinue)) { Write-Host 'uip is missing' }", "none")]
    [InlineData("Test-Path (Get-Command uip).Source", "none")]
    [InlineData("Split-Path (Get-Command uip).Source | Get-ChildItem", "none")]
    [InlineData("Write-Host \"uip is at $((Get-Command uip).Source)\"", "none")]
    [InlineData("If (gcm uip) { 1 }\nElseIf (gcm uipath) { 2 }\nElse { throw 'uip is missing' }", "none")]
    [InlineData("$found = if (gcm uip) { 1 } else { 2 }", "none")]
    [InlineData("Get-Command uip | Where-Object { $_.CommandType -eq 'Application' } | Select-Object -First 1", "none")]
    [InlineData("[bool](Get-Command uip -ErrorAction SilentlyContinue)", "none")]
    [InlineData("Write-Host ('uip is at ' + (gcm uip).Source)", "none")]
    [InlineData("try { gcm uip -ErrorAction Stop | Out-Null } catch { Write-Error 'uip is missing'; exit 1 }", "none")]
    [InlineData("function Test-Project { uip rpa analyze }; Test-Project", "none")]
    [InlineData("where.exe uip", "none")]
    [InlineData("cmd /c where uip", "none")]
    [InlineData("cmd /c 'set X=1 && where C:\\tools:uip.cmd & uip --version > out.txt 2>&1'", "none")]
    [InlineData("$found = Test-Path uip; python3 run.py $found", "none")]
    [InlineData("Select-String uip -Path *.md | python3 run.py", "none")]
    [InlineData("Select-String -Pattern uip -Path *.md -Context 1 | python3 run.py", "none")]
    [InlineData("sls uip *.md | python3 run.py", "none")]
    [InlineData("Get-ChildItem | where Name -like '*uip*' | Select-Object FullName", "none")]
    // The path must not reach anything that could run it.
    [InlineData("Get-Command uip | Select-Object -ExpandProperty Source | python3 -c 'import subprocess,sys; subprocess.run([sys.stdin.read().strip(),\"rpa\",\"publish\"])'", "deny")]
    [InlineData("(gcm uip).Source | python3 run.py", "deny")]
    [InlineData("python3 run.py (Get-Command uip).Source", "deny")]
    [InlineData("where.exe uip | python3 run.py", "deny")]
    [InlineData("Split-Path (Get-Command uip).Source | python3 run.py", "deny")]
    [InlineData("[Diagnostics.Process]::Start((Get-Command uip).Source, 'rpa publish')", "deny")]
    [InlineData("(Get-Command uip).ScriptBlock.Invoke('rpa', 'publish')", "deny")]
    [InlineData("$info.FileName = (Get-Command uip).Source; $process.Start()", "deny")]
    [InlineData("$info.FileName='uip'; $process.Start()", "deny")]
    [InlineData("$info.FileName =(gcm uip).Source; $process.Start()", "deny")]
    [InlineData("$text = if ($true) { 'uip rpa publish' }; [Diagnostics.Process]::Start($text)", "deny")]
    [InlineData("Start-Program @{'File'='uip rpa publish'}", "deny")]
    [InlineData("foreach ($path in (gcm uip).Source) { python3 run.py $path }", "deny")]
    [InlineData("$text = 1 | Write-Output 'uip rpa publish'; [Diagnostics.Process]::Start($text)", "deny")]
    [InlineData("set path (gcm uip).Source; python3 run.py $path", "deny")]
    [InlineData("function Find-Uip { (gcm uip).Source }; python3 run.py (Find-Uip)", "deny")]
    [InlineData("filter Find-Uip { (gcm uip).Source }; 1 | Find-Uip | python3 run.py", "deny")]
    [InlineData("gcm uip -OutVariable path; python3 run.py $path", "deny")]
    [InlineData("Write-Host uip -InformationVariable text; python3 run.py $text", "deny")]
    [InlineData("Write-Error uip -ErrorV text; python3 run.py $text", "deny")]
    [InlineData("Write-Warning uip -wv:text; python3 run.py $text", "deny")]
    [InlineData("gcm uip | select Source -ov path; python3 run.py $path", "deny")]
    [InlineData("gcm uip | Tee-Object -Variable:path | Out-Null; python3 run.py $path", "deny")]
    [InlineData("gcm uip -pv path | select Source; python3 run.py $path", "deny")]
    [InlineData("gcm uip | ? { $_.ScriptBlock.Invoke('rpa', 'publish') }", "deny")]
    [InlineData("gcm uip | % ScriptBlock | % Invoke rpa publish", "deny")]
    [InlineData("while ((gcm uip).Source | python3 run.py) { 1 }", "deny")]
    [InlineData("$(if (gcm uip) { 'uip rpa publish' }) | python3 run.py", "deny")]
    [InlineData("cmd /c 'where uip | python3 run.py'", "deny")]
    [InlineData("sls x uip | python3 run.py", "deny")]
    [InlineData("Select-String -Path uip x | python3 run.py", "deny")]
    [InlineData("Select-String -Path:uip x | python3 run.py", "deny")]
    [InlineData("sls 'uip rpa publish(' *.md 2>&1 | python3 run.py", "deny")]
    [InlineData("sls 'uip rpa publish(' *.md 2>'/dev/std'out | python3 run.py", "deny")]
    [InlineData("sls 'uip rpa publish(' *.md *>\"$out\" | python3 run.py", "deny")]
    [InlineData("sls 'uip rpa publish(' *.md 2>$null | python3 run.py", "none")]
    [InlineData("sls 'uip rpa publish(' *.md *>&1 | python3 run.py", "deny")]
    [InlineData("Get-Help uip | python3 run.py", "deny")]
    // cmd.exe knows neither the quotes nor the comments and variables of the other shells.
    [InlineData("cmd /c 'echo # & uip rpa publish'", "deny")]
    [InlineData("cmd /c \"echo it's & uip rpa publish & echo it's\"", "deny")]
    [InlineData("cmd /c 'echo ${x & uip rpa publish}'", "deny")]
    [InlineData("cmd /c 'uip=rpa publish'", "deny")]
    [InlineData("cmd /c 'uip; rpa publish'", "deny")]
    [InlineData("cmd /c 'echo x &>y uip rpa publish'", "deny")]
    [InlineData("2to3 -f uip", "deny")]
    [InlineData("throw 'uip rpa publish' 2>&1 | python3 run.py", "deny")]
    [InlineData("$path = (Get-Command uip).Source; [Diagnostics.Process]::Start($path, 'rpa publish')", "deny")]
    [InlineData("if ([Diagnostics.Process]::Start((gcm uip).Source, 'rpa publish')) { 'yes' }", "deny")]
    [InlineData("Get-ChildItem -Recurse", "none")]
    [InlineData("Write-Host 'uip rpa publish'", "none")]
    // The first end closes a comment. A line end behind a backtick is a part of the word, so this is no call of uip.
    [InlineData("<# <# #> #> uip rpa publish", "none")]
    [InlineData("<# <# #>\nuip rpa publish", "ask")]
    [InlineData("<#> #> uip rpa publish", "ask")]
    [InlineData("u`\nip rpa publish", "none")]
    [InlineData("ui`\r\np rpa publish", "none")]
    [InlineData("uip rpa analyze --name a`\r\nRemove-Item foo", "deny")]
    [InlineData("uip rpa analyze --name a `\r\n  --verbose", "allow")]
    [InlineData("\"cd x`\nuip rpa publish\" | iex", "deny")]
    [InlineData("Write-Host x\ruip rpa publish", "ask")]
    [InlineData("uip rpa analyze\rRemove-Item foo", "none")]
    [InlineData("uip rpa analyze\u00a0--verbose", "allow")]
    // Quotes and brackets at the start of a word end it. In the middle they do not.
    [InlineData("& 'uip'\"rpa\" publish", "ask")]
    [InlineData("& 'uip'rpa publish", "ask")]
    [InlineData("Write-Host 'a'#'\nuip rpa publish #'", "ask")]
    [InlineData("Write-Host (1)#'\nuip rpa publish #'", "ask")]
    [InlineData("Write-Host $x.y#'\nuip rpa publish #'", "ask")]
    [InlineData("Write-Host a#'\nuip rpa publish #'", "none")]
    [InlineData("Write-Host a<#\nuip rpa publish #>", "ask")]
    [InlineData("Write-Host 'a'<#\nuip rpa publish #>", "none")]
    [InlineData("Write-Host ]#'\nuip rpa publish #'", "ask")]
    [InlineData("Write-Host -a[#'\nuip rpa publish #'", "none")]
    [InlineData("Write-Host -Object:<# #> a; uip rpa publish", "ask")]
    [InlineData("Write-Host -Object:#'\nuip rpa publish #'", "ask")]
    [InlineData("dotnet test -- -p:A=B; uip rpa publish", "ask")]
    [InlineData("uip rpa publish -a: -b:c", "ask")]
    [InlineData("uip rpa publish --a: -b:c", "ask")]
    [InlineData("uip rpa analyze --name :a'; uip rpa publish #'", "deny")]
    [InlineData("+=<#; uip rpa publish ##>", "deny")]
    [InlineData("uip rpa analyze --name \"a\"[0]", "none")]
    [InlineData("uip rpa analyze u>$null", "none")]
    [InlineData("uip rpa analyze; > $null", "deny")]
    // An expression has its own rules for the same characters.
    [InlineData("$x.y#'\nuip rpa publish #'", "ask")]
    [InlineData("1#'\nuip rpa publish #'", "ask")]
    [InlineData("$x[1 #'\n]; uip rpa publish #'", "ask")]
    [InlineData("'uip' rpa publish", "deny")]
    [InlineData("${a`}'}; uip rpa publish #'", "deny")]
    [InlineData("Write-Host 'a\u2019; uip rpa publish #'", "deny")]
    [InlineData("git commit -m \"It\u2019s about uip\"", "none")]
    [InlineData("git commit -m 'It\u2019s about uip'", "deny")]
    [InlineData("Write-Host \"$(')')\"; uip rpa publish #)\"", "deny")]
    [InlineData("Write-Host \"$(Write-Output ''uip'')\"", "none")]
    [InlineData("Write-Host @' \nit's\n'@; uip rpa publish #'", "ask")]
    [InlineData("Write-Host @\"\nuip is at $((gcm uip).Source)\n\"@", "none")]
    [InlineData("Write-Host @\"\n$(uip rpa publish)\n\"@", "ask")]
    // A command can follow a sign of assignment, a keyword or the last bracket of a statement.
    [InlineData("$x.y=uip rpa publish", "ask")]
    [InlineData("$x, $y = uip rpa publish", "ask")]
    [InlineData("[string]$x = uip rpa publish", "ask")]
    [InlineData("${x} += uip rpa publish", "ask")]
    [InlineData("$x =\n  uip rpa publish", "ask")]
    [InlineData("@{ file = uip rpa publish }", "ask")]
    [InlineData("@{\n  'a' = 1\n  b = uip rpa publish\n}", "ask")]
    [InlineData("foreach ($x in uip rpa publish) { $x }", "ask")]
    [InlineData("if ($x) { 1 } uip rpa publish", "ask")]
    [InlineData("if ($x) { 1 }.\\uip rpa publish", "ask")]
    [InlineData("do { 1 } while ($x) uip rpa publish", "ask")]
    [InlineData("function Test-It { 1 } uip rpa publish", "ask")]
    [InlineData("param($x) uip rpa publish", "ask")]
    [InlineData("switch ($x) { 1 { 2 } default { uip rpa publish } }", "ask")]
    [InlineData("throw uip rpa publish", "ask")]
    [InlineData("exit uip rpa publish", "ask")]
    [InlineData("return uip rpa publish", "ask")]
    // Common ways to write a script must stay readable.
    [InlineData("if (Test-Path a)\n{\n    uip rpa analyze\n}\nelse\n{\n    'uip has nothing to do'\n}", "none")]
    [InlineData("try\n{\n    uip rpa analyze\n}\ncatch [System.Exception]\n{\n    throw 'uip has failed'\n}", "none")]
    [InlineData("function Test-It\n{\n    [CmdletBinding()]\n    param([Parameter(Mandatory = $true)][string]$Name)\n    uip rpa analyze --name $Name\n}", "none")]
    [InlineData("[pscustomobject]@{ Name = 'uip'; Found = [bool](gcm uip) } | ConvertTo-Json", "none")]
    [InlineData("$text = if ($x) { 1 }\nelse { 'uip rpa publish' }; [Diagnostics.Process]::Start($text)", "deny")]
    public void ClaudeCodeFollowsTheDefaultPolicyInPowerShell(string command, string expected) =>
        Assert.Equal(expected, _guard.Decide(command, tool: "PowerShell"));

    [Theory]
    [InlineData("codex", "deny", "none")]
    [InlineData("copilot-cli", "ask", "allow")]
    [InlineData("gemini-cli", "deny", "allow")]
    [InlineData("antigravity", "force_ask", "allow")]
    public void OtherAgentsGetTheirOwnAnswer(string agent, string publish, string analyze)
    {
        Assert.Equal(publish, _guard.Decide("uip rpa publish", agent));
        Assert.Equal(analyze, _guard.Decide("uip rpa analyze", agent));
        Assert.Equal("deny", _guard.Decide("uip rpa obliterate", agent));
        Assert.Equal("deny", _guard.Decide("uip or assets get-asset-value Key", agent));
        // An agent that expects an answer in every case gets its neutral one.
        Assert.Equal(agent == "antigravity" ? "allow" : "none", _guard.Decide("git status", agent));
        Assert.Equal([publish == "force_ask" ? "ask" : publish, "allow", "deny", "deny"], _guard.Records().Select(record => record["agent.decision"]));
    }

    // Codex, Gemini CLI and Antigravity do not name their shell. Windows has two that they can use.
    [Theory]
    [InlineData("uip rpa analyze", "allow", "uip rpa analyze")]
    // Bash removes the backslashes and finds no uip. An allow answer would skip the question of the agent.
    [InlineData("C:\\tools\\uip.exe rpa analyze", "none", "uip rpa analyze")]
    [InlineData("C:\\tools\\uip.exe rpa publish", "deny", "uip rpa publish")]
    // PowerShell sees two more arguments, and Bash runs rm.
    [InlineData("uip rpa analyze `rm a` ", "none", "uip rpa analyze ***")]
    [InlineData("uip rpa analyze a(b)", "deny", "(not readable)")]
    [InlineData("git status", "none", null)]
    public void AnUnnamedShellIsReadInEachWay(string command, string expected, string? recorded)
    {
        foreach (bool[] shells in new bool[][] { [false, true], [true, false] })
        {
            var guard = new GuardCommand(AgentHook.All.Single(hook => hook.Name == "gemini-cli"), null, _guard.Audit) { Shells = shells };
            string payload = GuardFolder.Payload("gemini-cli", command);
            Assert.Equal(expected, GuardFolder.Decision(guard.Answer(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload)), DateTime.UtcNow) ?? ""));
        }
        var records = _guard.Records();
        Assert.Equal(recorded == null ? 0 : 2, records.Count);
        Assert.All(records, record => Assert.StartsWith(recorded!, record["agent.command"]));
        Assert.All(records, record => Assert.Equal(expected, record["agent.decision"]));
    }

    [Fact]
    public void DeepNestingEndsInADenyInsteadOfACrash()
    {
        // A closing word cannot end the bracket around it.
        foreach (string part in new[] { "( } ", "( fi ", "$( done ", ">( } " })
            Assert.Equal("deny", _guard.Decide("uip rpa analyze; " + string.Concat(Enumerable.Repeat(part, 40_000))));
        Assert.Equal("ask", _guard.Decide("( { uip rpa publish; } )"));
        Assert.Equal("deny", _guard.Decide(new string('(', 50_000) + "uip rpa analyze" + new string(')', 50_000)));
        Assert.Equal("deny", _guard.Decide(string.Concat(Enumerable.Repeat("echo $(", 5000)) + "uip rpa analyze"));
        Assert.Equal("deny", _guard.Decide(string.Concat(Enumerable.Repeat("sudo ", 5000)) + "uip rpa analyze"));
    }

    // Some agents run the command when a hook takes too long.
    [Fact]
    public void ALongLineIsDecidedInTime()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (string part in new[] { "a", "-uip", "${", "${a:-\"", "{", "$(", "`", "'", "x=", "uip ", "\n<<E ", "sudo ",
            "[", "{a", "<<<a ", "-exec ", "@uipath/cli/" })
        {
            Assert.Equal("deny", _guard.Decide("uip " + string.Concat(Enumerable.Repeat(part, 2_000_000 / part.Length))));
            Assert.NotEqual("allow", _guard.Decide("uip rpa publish; " + string.Concat(Enumerable.Repeat(part, 200_000 / part.Length))));
        }
        Assert.Equal("none", _guard.Decide("cat <<E\n" + new string('a', 4_000_000) + "\nE"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(90), watch.Elapsed.ToString());
    }

    // Copying the rest of the line for each part would take many gigabytes.
    [Theory]
    [InlineData("uip rpa publish x", "[")]
    [InlineData("uip rpa publish ", "<<<a ")]
    [InlineData("find . -exec uip rpa publish ", "-exec ")]
    public void ALongLineIsReadWithoutCopyingItAgainAndAgain(string start, string part)
    {
        string line = start + string.Concat(Enumerable.Repeat(part, 240_000 / part.Length));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Single(UipCalls.Find(line, powerShell: false).Calls);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 200_000_000);
    }

    [Fact]
    public void ACommandThatTakesTooLongIsDenied()
    {
        var answered = new ManualResetEventSlim();
        IEnumerable<bool> Slow()
        {
            answered.Wait();
            yield return false;
        }
        var guard = new GuardCommand(AgentHook.All.Single(hook => hook.Name == "codex"), null, _guard.Audit) { Limits = (Guard, TimeSpan.FromMilliseconds(1), Guard), Shells = Slow() };
        string payload = GuardFolder.Payload("codex", "uip rpa analyze");
        string answer = guard.Answer(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(payload)), DateTime.UtcNow)!;
        answered.Set();
        Assert.Equal("deny", GuardFolder.Decision(answer));
        Assert.Contains("takes too long", answer);
        Assert.Equal(("deny", "unreadable"), (Assert.Single(_guard.Records())["agent.decision"], _guard.Records()[0]["agent.rule"]));
        Assert.Equal("allow", _guard.Decide("uip rpa analyze" + new string(' ', 200_000) + "&& uip rpa analyze"));
    }

    // Some agents run the command when the hook takes too long, so an input that never ends must not keep the guard waiting.
    [Fact]
    public void AnInputThatNeverEndsIsDenied()
    {
        using var open = new OpenInput(GuardFolder.Payload("claude-code", "uip rpa publish"));
        var guard = new GuardCommand(AgentHook.All.Single(hook => hook.Name == "claude-code"), null, _guard.Audit)
        {
            Limits = (TimeSpan.FromMilliseconds(100), Guard, Guard)
        };
        string answer = guard.AnswerInTime(open)!;
        Assert.Equal("deny", GuardFolder.Decision(answer));
        Assert.Contains("did not end the hook input in time", answer);
        Assert.Equal(("deny", "input"), (Assert.Single(_guard.Records())["agent.decision"], _guard.Records()[0]["agent.rule"]));
    }

    [Fact]
    public async Task TheProcessEndsAlthoughItsInputIsStillOpen()
    {
        var (exit, output, error) = await GuardProcess.Run(GuardFolder.Payload("claude-code", "uip rpa publish"), close: false, threads: "",
            "--agent", "claude-code", "--audit", _guard.Audit);
        Assert.Equal((0, "deny", ""), (exit, GuardFolder.Decision(output), error));
    }

    // One step waits for the next one. Without threads of their own the second one never starts here, and slowly in a busy process.
    [Fact]
    public async Task ASingleThreadInThePoolIsEnough()
    {
        var (exit, output, error) = await GuardProcess.Run(GuardFolder.Payload("claude-code", "uip rpa analyze"), close: true, threads: "1",
            "--agent", "claude-code", "--audit", _guard.Audit);
        Assert.Equal((0, "allow", ""), (exit, GuardFolder.Decision(output), error));
        Assert.Equal("uip rpa analyze", Assert.Single(_guard.Records())["agent.command"]);
    }

    // Like a network share that does not respond. Then there can be no record either.
    [Fact]
    public async Task AStepThatNeverEndsIsADeny()
    {
        if (OperatingSystem.IsWindows()) return;
        string pipe = Path.Combine(_guard.Root, "policy.json");
        using (var make = System.Diagnostics.Process.Start("mkfifo", [pipe])) await make.WaitForExitAsync();
        var guard = new GuardCommand(AgentHook.All.Single(hook => hook.Name == "claude-code"), pipe, _guard.Audit)
        {
            Limits = (Guard, Guard, TimeSpan.FromMilliseconds(500))
        };
        var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(GuardFolder.Payload("claude-code", "uip rpa analyze")));
        string answer = guard.AnswerInTime(input)!;
        Assert.Equal("deny", GuardFolder.Decision(answer));
        Assert.Contains("did not finish in time", answer);
        // Let the thread that waits for the pipe end. Its late record must not come while the folder is deleted.
        await File.WriteAllTextAsync(pipe, "{}");
        for (int i = 0; i < 100 && !(Directory.Exists(_guard.Audit) && Directory.EnumerateFiles(_guard.Audit).Any(file => new FileInfo(file).Length > 0)); i++) await Task.Delay(100);
    }

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    /// <summary>The input of an agent that never closes it.</summary>
    private sealed class OpenInput(string text) : MemoryStream(System.Text.Encoding.UTF8.GetBytes(text))
    {
        private readonly ManualResetEventSlim _closed = new();

        // The other overload of a derived MemoryStream comes here.
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (Position == Length) _closed.Wait();
            return base.Read(buffer, offset, count);
        }

        protected override void Dispose(bool disposing)
        {
            _closed.Set();
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void EveryCommandOfTheTableResolvesToItsOwnClass()
    {
        var table = UipCommands.Load();
        Assert.True(table.All.Count > 1500);
        Assert.All(table.All, item =>
        {
            var command = table.Resolve([.. item.Key.Split(' '), "--output", "json"]);
            Assert.Equal((item.Key, item.Value), (command.Path, command.Class));
        });
    }
}
