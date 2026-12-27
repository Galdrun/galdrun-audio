"""Pack releases/<component>/<target> into GitHub release assets.

Usage: python3 package.py <repo root> <version> <out dir>
Linux targets become .tar.gz with explicit modes (drvfs reports 777 for every file);
everything else becomes .zip. Each archive also gets the repo's LICENSE.md and TRADEMARK.md.
Every target with both a server and a core release also gets a server bundle: both in
one archive, their licences merged, with the start script and README from bundle/.
The appliances' OTA kernel bundles in releases/kernel go up as they are: the server
takes them by name (galdrun-kernel-v<version>-<board>.tar.gz).
"""
import io, os, shutil, sys, tarfile, zipfile

root, version, out = sys.argv[1:4]
rel = os.path.join(root, 'releases')
bundle = os.path.join(root, 'scripts', 'release', 'bundle')
extra = ['LICENSE.md', 'TRADEMARK.md']
EXEC = {'galdrun-client', 'galdrun-update.sh', 'galdrun-core', 'galdrun-server', 'galdrun-migration', 'run.sh', 'start.sh', 'createdump'}

def tree(src, prefix='', skip=()):
    for d, dirs, names in os.walk(src):
        if d == src:
            dirs[:] = [n for n in dirs if n not in skip]
        for n in sorted(names):
            p = os.path.join(d, n)
            yield p, prefix + os.path.relpath(p, src).replace(os.sep, '/')

jobs = []  # (archive base name, [(file, name in archive)])
for component in ('client', 'server-core', 'server', 'migration'):
    for target in sorted(os.listdir(os.path.join(rel, component))):
        src = os.path.join(rel, component, target)
        # One archive per device: connector2, connector3; rpi1, rpi3, rpi4, rpi5.
        if target in ('raumfeld', 'raspberrypi'):
            for board in sorted(os.listdir(src)):
                jobs.append((f'galdrun-{component}-{version}-{board}', list(tree(os.path.join(src, board)))))
        else:
            jobs.append((f'galdrun-{component}-{version}-{target}', list(tree(src))))

servers = set(os.listdir(os.path.join(rel, 'server')))
for target in sorted(servers & set(os.listdir(os.path.join(rel, 'server-core')))):
    server = os.path.join(rel, 'server', target)
    core = os.path.join(rel, 'server-core', target)
    start = ['start.sh'] if target.startswith('linux-') else ['start.cmd', 'start.ps1']
    files = [*tree(server, 'server/', skip={'licenses'}), *tree(core, 'core/', skip={'licenses'}),
             *tree(os.path.join(server, 'licenses'), 'licenses/'),
             *tree(os.path.join(core, 'licenses'), 'licenses/'),
             *((os.path.join(bundle, n), n) for n in ['README.md', *start])]
    names = [name for _, name in files]
    clashes = sorted({n for n in names if names.count(n) > 1})
    assert not clashes, f'{target}: the same file in server and core: {clashes}'
    jobs.append((f'galdrun-server-bundle-{version}-{target}', files))

os.makedirs(out, exist_ok=True)
for base, files in jobs:
    files += [(os.path.join(root, n), n) for n in extra]
    if '-linux-' in base:
        path = os.path.join(out, base + '.tar.gz')
        with tarfile.open(path, 'w:gz') as tar:
            for p, name in files:
                info = tar.gettarinfo(p, f'{base}/{name}')
                leaf = name.rsplit('/', 1)[-1]
                info.mode = 0o755 if leaf in EXEC or '.so' in leaf else 0o644
                info.uid = info.gid = 0
                info.uname = info.gname = 'root'
                with open(p, 'rb') as f:
                    tar.addfile(info, f)
    else:
        path = os.path.join(out, base + '.zip')
        with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for p, name in files:
                z.write(p, f'{base}/{name}')
    print(f'{os.path.getsize(path) / 1e6:8.1f} MB  {os.path.basename(path)}')

kernels = os.path.join(rel, 'kernel')
for name in sorted(os.listdir(kernels)) if os.path.isdir(kernels) else []:
    if name.startswith('galdrun-kernel-v') and name.endswith('.tar.gz'):
        shutil.copyfile(os.path.join(kernels, name), os.path.join(out, name))
        print(f'{os.path.getsize(os.path.join(out, name)) / 1e6:8.1f} MB  {name}')
