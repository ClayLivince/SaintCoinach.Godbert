"""Validate public text inventories. Run from the repository root with Python 3."""
from datetime import date
from hashlib import sha256
import json
from pathlib import Path
import re

def check(condition, message):
    if not condition:
        raise ValueError(message)

def load(folder, name, digest, limit):
    file = folder / name
    check(not file.is_symlink() and file.stat().st_size <= limit, file)
    data = file.read_bytes()
    check(sha256(data).hexdigest() == digest, file)
    check(b'\r' not in data and (not data or data.endswith(b'\n')), file)
    return data.decode('ascii').splitlines()

def verify(folder):
    print(folder, flush=True)
    check(not folder.is_symlink() and not folder.parent.is_symlink(), folder)
    check({p.name for p in folder.iterdir()} == {'version.json','items.tsv','layouts.tsv'}, folder)
    meta = folder / 'version.json'
    check(not meta.is_symlink() and meta.stat().st_size <= 8192, meta)
    m = json.loads(meta.read_bytes())
    check(set(m) == set('Region Label Build Date Count Items Layouts Scanner'.split()), meta)
    check(m['Scanner'] in (1,2) and m['Region'] in ('global','cn','kr','tc','benchmark'), meta)
    check((folder.parent.name, folder.name) == (m['Region'],m['Label']), meta)
    check(re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9_.-]{0,62}(?<!\.)',m['Label']), meta)
    check(re.fullmatch(r'[0-9.]{0,40}',m['Build']), meta)
    date.fromisoformat(m['Date'])
    items = iter(load(folder,'items.tsv',m['Items'],95_000_000))
    header = next(items).split('\t')
    check(header[:3] == ['SC1',m['Build'],'None'] and len(header)==5 and
          all(x in ('0','1') for x in header[3:]), header)
    count, last, group, pattern = 0, '', '', None
    name = r'[A-Za-z0-9_./-]{1,160}'
    archive_entry = (r'[a-f0-9]{6}(\.d)?',r'[a-f0-9]{8}(/[a-f0-9]{8})?')
    rules = {
        'Sheets': ('EXH',name), 'Rows': (name,r'-?\d{1,10}(\.\d{1,10})?'),
        'Files': archive_entry, 'Sounds': archive_entry,
        'Icons': ('Icon',r'\d{1,10}'), 'Maps': ('Map',r'\d{1,10}'),
        'Icon sets': ('Set',r'\d{1,10}'), 'Studio': (name,r'[A-Za-z0-9_]+:-?\d{1,10}')}
    sheets=set()
    for line in items:
        if line.startswith('#'):
            kind, scope, warning = line[1:].split('\t')
            key = kind+'\t'+scope
            check(key > group and warning in ('0','1'), line)
            group, last = key, ''
            if kind=='Studio' and scope in ('AVFX files','PAP files'):
                pattern=re.compile('[a-f0-9]{64}')
            else:
                scope_pattern, ids=rules[kind]
                check(re.fullmatch(scope_pattern,scope),line)
                pattern=re.compile(ids)
        else:
            check(pattern and pattern.fullmatch(line) and line > last,(group,line))
            if kind=='Sheets':
                sheets.add(line)
            last=line
            count+=1
    check(sheets and count==m['Count'] and count<=12_000_000,count)
    last=''
    for row in load(folder,'layouts.tsv',m['Layouts'],32_000_000):
        sheet, layout=row.split('\t')
        check(sheet in sheets and sheet>last and re.fullmatch('[0-9A-F]+',layout),sheet)
        check(len(layout)%8==6 and len(layout)<=524286 and layout[:2] in ('00','01'),sheet)
        last=sheet
    check(bool(last)==(m['Scanner']==2),'Missing layout data')
    print(f'{count:,} IDs, {len(sheets):,} sheets')

for file in sorted(Path('inventories').glob('*/*/version.json')):
    verify(file.parent)
json.loads(Path('metadata/IconRemarks.json').read_bytes())
