import json,time,threading,re,os,ssl,urllib.request,urllib.error,http.server,socketserver
from urllib.parse import urlparse,parse_qs
B='http://127.0.0.1:8096'; GUID='d793e3f9-364f-4640-9ebb-7c807bfcb90e'; fails=[]
def ok(n,c,i=''):
    print(('PASS ' if c else 'FAIL ')+n,'' if c else str(i)[:500])
    if not c: fails.append(n)
def V(k,l,t='Trailer',o=True,d='2026-01-01',s='YouTube'): return dict(key=k,iso_639_1=l,type=t,official=o,published_at=d,site=s,name=k)
D={ # id: (original language, videos)
 1179380:('ml',[V('EA-a7RR-7DY','ml'),V('oUJG5qeNHJs','ml','Teaser',d='2026-02-01')]),
 101:('ml',[V('en_trailer1','en'),V('ml_teaser01','ml','Teaser')]),
 102:('ml',[V('ta_trailer1','ta'),V('te_trailer1','te'),V('ml_vimeo001','ml',s='Vimeo'),V('ml_clip0001','ml','Clip')]),
 103:('hi',[V('hi_teaser01','hi','Teaser')]),
 104:('ko',[V('ko_trailer1','ko'),V('en_trailer4','en')]),
 105:('ml',[V('unoff_new01','ml',o=False,d='2026-09-09'),V('off_old0001','ml',d='2026-01-01'),V('off_new0001','ml',d='2026-05-05')]),
 106:('ml',[]), 107:('ml',[V('locked_t001','ml')]), 108:('ml',[V('mustnot_001','ml')]),
 201:('ta',[V('tv_trailer1','ta')])}
st={'mode':'ok'}; mine=[]
class H(http.server.BaseHTTPRequestHandler):
    protocol_version='HTTP/1.1'
    def log_message(s,*a): pass
    def do_GET(s):
        u=urlparse(s.path); q=parse_qs(u.query); code,b=404,{'status_code':34}
        m=re.fullmatch(r'/3/(movie|tv)/(\d+)(/videos)?',u.path); il=q.get('include_video_language')
        if m and il:
            mine.append(s.path)
            if st['mode']=='down': code=500
            elif st['mode']=='hang': time.sleep(20)
            elif int(m[2]) in D:
                l,v=D[int(m[2])]; r={'results':[x for x in v if x['iso_639_1'] in il[0].split(',')]}
                code,b=200,(r if m[3] else {'id':int(m[2]),'original_language':l,'videos':r})
        d=json.dumps(b).encode()
        try: s.send_response(code); s.send_header('Content-Type','application/json'); s.send_header('Content-Length',str(len(d))); s.end_headers(); s.wfile.write(d)
        except OSError: pass
class S(socketserver.ThreadingMixIn,http.server.HTTPServer): daemon_threads=True
srv=S(('127.0.0.1',443),H); c=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); c.load_cert_chain('/tmp/c.pem','/tmp/k.pem'); srv.socket=c.wrap_socket(srv.socket,server_side=True); threading.Thread(target=srv.serve_forever,daemon=True).start()
tok=None
def req(m,p,body=None):
    a='MediaBrowser Client="Test", Device="t", DeviceId="t", Version="1"'+(f', Token="{tok}"' if tok else '')
    r=urllib.request.Request(B+p,method=m,data=None if body is None else json.dumps(body).encode(),headers={'Authorization':a,'Content-Type':'application/json'})
    try: x=urllib.request.urlopen(r,timeout=60)
    except urllib.error.HTTPError as e: x=e
    d=x.read()
    try: d=json.loads(d)
    except Exception: d=d.decode('utf8','replace')
    return x.status,d
for _ in range(120):
    time.sleep(1)
    try:
        if req('GET','/Startup/User')[0]==200: break
    except Exception: pass
print('Jellyfin',req('GET','/System/Info/Public')[1]['Version'])
req('POST','/Startup/Configuration',{'UICulture':'en-US','MetadataCountryCode':'US','PreferredMetadataLanguage':'en'}); req('POST','/Startup/User',{'Name':'boss','Password':'pw'}); req('POST','/Startup/Complete')
d=req('POST','/Users/AuthenticateByName',{'Username':'boss','Pw':'pw'})[1]; tok=d['AccessToken']; uid=d['User']['Id']
def key(k):
    x=req('GET',f'/Plugins/{GUID}/Configuration')[1]; x['TmdbApiKey']=k; assert req('POST',f'/Plugins/{GUID}/Configuration',x)[0]==204
def movie(i,nfo=None):
    p=f'/tmp/jf/media/movies/Film{i} (2026) [tmdbid-{i}]'; os.makedirs(p,exist_ok=True); open(f'{p}/Film{i} (2026) [tmdbid-{i}].strm','w').write('http://127.0.0.1:1/x.mkv')
    if nfo: open(f'{p}/movie.nfo','w').write(nfo)
for i in (1179380,101,102,103,104,105,106,107): movie(i)
movie(108,'<movie><title>Has Own</title><tmdbid>108</tmdbid><trailer>https://www.youtube.com/watch?v=myown_00001</trailer></movie>')
p='/tmp/jf/media/tv/Show (2026) [tmdbid-201]/Season 01'; os.makedirs(p); open(p+'/Show S01E01.strm','w').write('http://127.0.0.1:1/y.mkv')
os.system('chmod -R a+rwX /tmp/jf/media')
def lib(n,t,path): return req('POST',f'/Library/VirtualFolders?name={n}&collectionType={t}&refreshLibrary=true',{'LibraryOptions':{'Enabled':True,'PathInfos':[{'Path':path}],'PreferredMetadataLanguage':'en','MetadataCountryCode':'US'}})[0]
def items():
    r=req('GET',f'/Items?userId={uid}&recursive=true&includeItemTypes=Movie,Series&fields=RemoteTrailers,ProviderIds,Overview,Path,Settings')[1]['Items']
    return {int(x['ProviderIds'].get('Tmdb',0)):x for x in r}
def scan(want=None):
    task=lambda:[x for x in req('GET','/ScheduledTasks')[1] if x['Key']=='RefreshLibrary'][0]
    for _ in range(40):
        if task()['State']!='Idle': break
        time.sleep(.25)
    for _ in range(120):
        t=[x for x in req('GET','/ScheduledTasks')[1] if x['Key']=='RefreshLibrary'][0]
        if t['State']=='Idle': break
        time.sleep(1)
    time.sleep(6)
def refresh(i,q='metadataRefreshMode=FullRefresh&imageRefreshMode=Default'): return req('POST',f"/Items/{i}/Refresh?{q}")[0]
tr=lambda x:[t['Url'].split('v=')[1] for t in x.get('RemoteTrailers') or []]
# existing library, before Torvia has a key
print('libs',lib('Movies','movies','/media/movies'),lib('TV','tvshows','/media/tv')); scan(); print(req('POST','/Library/Refresh')[0]); scan(); I=items(); print(req('GET',f'/Items?userId={uid}&recursive=true&fields=ProviderIds,Path')[1].get('TotalRecordCount'),os.listdir('/tmp/jf/media')); print({k:tr(v) for k,v in I.items()})
ok('all found, none has a trailer yet',len(I)==10 and all(not tr(v) for k,v in I.items() if k!=108),I.keys()); ok('no key: no lookups',not mine)
x=req('GET',f"/Users/{uid}/Items/{I[107]['Id']}")[1]; x['LockData']=True; print('lock',req('POST',f"/Items/{I[107]['Id']}",x)[0])
x=req('GET',f"/Users/{uid}/Items/{I[108]['Id']}")[1]; x['RemoteTrailers']=[{'Url':'https://www.youtube.com/watch?v=myown_00001','Name':'Mine'}]; print('set',req('POST',f"/Items/{I[108]['Id']}",x)[0]); before=items(); ok('own trailer is set before',tr(before[108])==['myown_00001'],tr(before[108])); key('0'*32)
# whole library: Refresh metadata -> Search for missing metadata
for v in req('GET','/Library/VirtualFolders')[1]: refresh(v['ItemId'],'recursive=true&metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh')
time.sleep(25); scan(); I=items(); got={k:tr(v) for k,v in I.items()}; print(got)
for k,w,n in((1179380,['EA-a7RR-7DY'],'Cosmic Samson case'),(101,['en_trailer1'],'trailer in English beats own teaser'),(102,['ta_trailer1'],'language order, YouTube and type only'),(103,['hi_teaser01'],'teaser when no trailer'),(104,['ko_trailer1'],'own language outside the list first'),(105,['off_new0001'],'official, then newest'),(106,[],'nothing on TMDB'),(107,[],'locked title left alone'),(108,['myown_00001'],'own trailer kept'),(201,['tv_trailer1'],'series')): ok(n,got.get(k)==w,got.get(k))
ok('URL format',I[1179380]['RemoteTrailers'][0]['Url']=='https://www.youtube.com/watch?v=EA-a7RR-7DY')
ok('no lookup for titles with a trailer / locked',not any('/108' in m or '/107' in m for m in mine))
f=lambda d:{k:(v['Name'],v.get('Overview'),v.get('ImageTags'),v['ProviderIds'],v.get('PreferredMetadataLanguage'),v.get('ProductionYear')) for k,v in d.items()}
ok('no other field changed',f(before)==f(I),[(a,b) for a,b in zip(f(before).items(),f(I).items()) if a!=b])
n=len(mine); refresh(I[1179380]['Id']); time.sleep(5); ok('second refresh: no new lookup',len(mine)==n and tr(items()[1179380])==['EA-a7RR-7DY'])
refresh(I[1179380]['Id'],'metadataRefreshMode=FullRefresh&imageRefreshMode=Default&replaceAllMetadata=true'); time.sleep(6); ok('replace all metadata keeps a trailer',tr(items()[1179380])==['EA-a7RR-7DY'])
# new title, plain scan
D[109]=('te',[V('te_new00001','te')]); movie(109); os.system('chmod -R a+rwX /tmp/jf/media'); req('POST','/Library/Refresh'); scan(); ok('new movie: trailer by itself on scan',tr(items().get(109,{}))==['te_new00001'])
# TMDB hangs: many new titles, one wait only
st['mode']='hang'; n=len(mine)
for i in range(300,320): D[i]=('ml',[V(f'x_{i}_xxxxxx','ml')]); movie(i)
os.system('chmod -R a+rwX /tmp/jf/media'); t=time.time(); req('POST','/Library/Refresh'); scan(); I=items(); print('scan with TMDB hanging: %ds, lookups %d'%(time.time()-t,len(mine)-n))
ok('TMDB down: scan finishes, titles added',all(i in I for i in range(300,320)) and time.time()-t<60 and len(mine)-n<20,(time.time()-t,len(mine)-n))
print('FAILED:',fails or 'none'); raise SystemExit(bool(fails))
