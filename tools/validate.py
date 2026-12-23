#!/usr/bin/env python3
"""Regenerate standalone C#, run both test suites, and compare the collection."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--start-at', choices=['csharp', 'compare'],
                        help='Resume at C# and A/B regressions or the final collection comparison')
    parser.add_argument('--output', type=Path, default=ROOT / 'artifacts' / 'validation',
                        help='Directory for the collection comparison report')
    parser.add_argument('--allow-unavailable-resources', action='store_true',
                        help='Allow cases explicitly classified as external-resource; never allow output mismatches')
    args = parser.parse_args()
    output = args.output.resolve()
    npm = shutil.which('npm') or 'npm'
    build = ROOT / 'tools/node-reference/.build'
    built = build / 'provenance.json'
    javascript = build / 'src/main-generated/javascript'
    modules = ['TextTemplateInterpreter', 'Externals', 'TextTemplateLexer',
               'TextTemplateParser', 'TextTemplateParserVisitor']
    if not args.start_at or not built.is_file() or any(
            not (javascript / f'{module}.js').is_file() for module in modules):
        print('Build local Node reference', flush=True)
        result = subprocess.run([npm, 'run', 'build', '--prefix', 'tools/node-reference'], cwd=ROOT)
        if result.returncode:
            return result.returncode
    expected = ROOT / 'tests/node-reference/golden/provenance.json'
    if json.loads(built.read_bytes()) != json.loads(expected.read_bytes()):
        print(f'Reference provenance mismatch. Compare {built} with {expected}.', file=sys.stderr)
        return 1

    stages = [] if args.start_at else [
        ('Generate C#', ['dotnet', 'run', '--project', 'src/TextTemplate.Compiler', '--', '--root', 'reference', '--output', 'Generated']),
        ('Build runner and library', ['dotnet', 'build', 'src/TextTemplate.Runner', '--nologo']),
        ('Node regressions', [npm, 'test', '--prefix', 'tools/node-reference']),
    ]
    if args.start_at != 'compare':
        stages.append(('C# and A/B regressions', ['dotnet', 'test', 'tests/TextTemplate.Tests', '--nologo']))
    for name, command in stages:
        print('\n' + name, flush=True)
        result = subprocess.run(command, cwd=ROOT)
        if result.returncode:
            print(f'{name} failed (exit {result.returncode}).', file=sys.stderr)
            return result.returncode
    print('\nCompare reference collection', flush=True)
    (output / 'report.json').unlink(missing_ok=True)
    result = subprocess.run([sys.executable, 'tools/parity/compare.py', '--output', str(output)], cwd=ROOT)
    print('Comparison report: ' + str(output / 'report.json'), flush=True)
    if result.returncode == 0:
        return 0
    if result.returncode == 1 and args.allow_unavailable_resources:
        try:
            cases = json.loads((output / 'report.json').read_text())['templates']
            unavailable = [case['template'] for case in cases if case['status'] == 'external-resource']
            if cases and unavailable and all(case['status'] in ('match', 'external-resource') for case in cases):
                print('Local validation passed. Unavailable external cases: ' + ', '.join(unavailable))
                return 0
        except (OSError, KeyError, ValueError, TypeError):
            pass
    return result.returncode


if __name__ == '__main__':
    raise SystemExit(main())
