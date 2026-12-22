import json, glob, os, re
src=r'D:\AI\projects\zenless-optimizer-0delay\packages\zzz\dm-localization\src\assets\locales\en'
aliases={}
for path in glob.glob(os.path.join(src,'char_*_gen.json')):
    stem=os.path.basename(path)
    key=re.sub(r'^char_(.*)_gen\.json$',r'\1',stem)
    d=json.load(open(path,encoding='utf-8'))
    full=d.get('fullName')
    if full:
        aliases[full]=key
out=json.dumps(aliases,indent=2,ensure_ascii=False,sort_keys=True)
open('Data/catalogs/agent_full_names.json','w',encoding='utf-8').write(out+'\n')
print(len(aliases),'aliases')
