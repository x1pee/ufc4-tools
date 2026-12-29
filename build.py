"""Build the three original Windows helpers in a fresh directory, without launching them."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess

HERE = Path(__file__).resolve().parent
PROJECTS = {'hud':'UFC4KeyboardHUD', 'window':'UFC4CaptureWindow', 'captions':'UFC4CaptionOverlay'}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--out', type=Path, default=HERE / 'build' / 'KeyboardHUD')
    dest = parser.parse_args().out.resolve()
    if os.name != 'nt':
        raise SystemExit('Build on 64-bit Windows with .NET Framework 4.8.')
    compiler = Path(os.environ['SystemRoot']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    if not compiler.is_file():
        raise SystemExit('Missing x64 .NET Framework compiler.')
    if dest.exists() and any(dest.iterdir()):
        raise SystemExit('Select an empty output directory. Existing files are never overwritten.')
    dest.mkdir(parents=True, exist_ok=True)
    for project, binary in PROJECTS.items():
        cmd = [str(compiler), '/nologo', '/target:winexe', '/platform:x64', '/optimize+',
               '/langversion:5', '/codepage:65001', '/out:'+str(dest/(binary+'.exe')),
               '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll',
               '/r:System.Windows.Forms.dll', '/r:System.Web.Extensions.dll',
               *[str(p) for p in sorted((HERE/project).glob('*.cs'))]]
        if project == 'hud':
            cmd.append(str(HERE/'integration'/'ConorHotkeyBridge.cs'))
        subprocess.run(cmd, check=True, creationflags=subprocess.CREATE_NO_WINDOW,
                       env={**os.environ,'TEMP':str(dest),'TMP':str(dest)})
    for name in ('combos.json','tactics.json'):
        shutil.copyfile(HERE/'hud'/name,dest/name)
    for name in ('apply_glyphs.py','apply_swf_buttons.py','render_bitmap_keys.py','gnf_codec.py',
                 'compressed_codec.py','swf_button_codec.py','ps8-raw-manifest.json'):
        shutil.copyfile(HERE/'icons'/name,dest/name)
    print(dest)


if __name__ == '__main__':
    main()
