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
import zlib,struct
k=lambda t,d:struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d))
PNG=b'\x89PNG\r\n\x1a\n'+k(b'IHDR',struct.pack('>IIBBBBB',60,90,8,2,0,0,0))+k(b'IDAT',zlib.compress((b'\0'+b'\x99\x22\x44'*60)*90))+k(b'IEND',b'')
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
        if u.path.startswith('/3/find/tt'):
            mine.append(s.path); f=u.path.split('/')[-1]; code,b=200,{'movie_results':[{'id':101}] if f=='tt1234567' else [],'tv_results':[{'id':201}] if f=='tt7654321' else []}
        if m and q.get('append_to_response')==['images']: mine.append(s.path); code,b=200,{'id':int(m[2]),'original_language':'ml','images':{'posters':[{'file_path':'/p%s.png'%m[2],'iso_639_1':'ml','width':900,'vote_average':5,'vote_count':2}],'backdrops':[],'logos':[]}}
        d=json.dumps(b).encode()
        if u.path.startswith('/t/p/'):
            d=PNG; s.send_response(200); s.send_header('Content-Type','image/png'); s.send_header('Content-Length',str(len(d))); s.end_headers(); s.wfile.write(d); return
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
def key(k,**kw):
    x=req('GET',f'/Plugins/{GUID}/Configuration')[1]; x['TmdbApiKey']=k; x.update(kw); assert req('POST',f'/Plugins/{GUID}/Configuration',x)[0]==204
def movie(i,nfo=None):
    p=f'/tmp/jf/media/movies/Film{i} (2026) [tmdbid-{i}]'; os.makedirs(p,exist_ok=True); open(f'{p}/Film{i} (2026) [tmdbid-{i}].strm','w').write('http://127.0.0.1:1/x.mkv')
    if nfo: open(f'{p}/movie.nfo','w').write(nfo)
for a in ('Imdb One (2026) [imdbid-tt1234567]','Imdb None (2026) [imdbid-tt9999999]','Nothing (2026)'):
    os.makedirs('/tmp/jf/media/movies/'+a); open(f'/tmp/jf/media/movies/{a}/{a}.strm','w').write('http://127.0.0.1:1/x.mkv')
p='/tmp/jf/media/tv/Imdb Show (2026) [imdbid-tt7654321]/Season 01'; os.makedirs(p); open(p+'/Imdb Show S01E01.strm','w').write('http://127.0.0.1:1/y.mkv')
os.system('chmod -R a+rwX /tmp/jf/media')
def lib(n,t,path): return req('POST',f'/Library/VirtualFolders?name={n}&collectionType={t}&refreshLibrary=true',{'LibraryOptions':{'Enabled':True,'PathInfos':[{'Path':path}],'PreferredMetadataLanguage':'en','MetadataCountryCode':'US'}})[0]
def byname():
    N={'tt1234567':'Imdb One','tt7654321':'Imdb Show','tt9999999':'Imdb None'}
    return {N.get(x['ProviderIds'].get('Imdb'),'other'):x for x in req('GET',f'/Items?userId={uid}&recursive=true&includeItemTypes=Movie,Series&fields=RemoteTrailers,ProviderIds')[1]['Items']}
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

import hashlib,subprocess
def repo(v,z):
    d=[{'category':'General','guid':GUID,'name':'Torvia','owner':'h','overview':'o','description':'d','imageUrl':'','versions':[{'version':v,'changelog':'c','targetAbi':'12.1.0.0','sourceUrl':'http://127.0.0.1:9912/'+z,'checksum':hashlib.md5(open('/tmp/repo/'+z,'rb').read()).hexdigest(),'timestamp':'2026-12-29T00:00:00Z'}]}]
    json.dump(d,open('/tmp/repo/manifest.json','w'))
threading.Thread(target=socketserver.ThreadingTCPServer(('127.0.0.1',9912),lambda *a:http.server.SimpleHTTPRequestHandler(*a,directory='/tmp/repo')).serve_forever,daemon=True).start()
def restart():
    subprocess.run(['docker','restart','jf'],check=True,capture_output=True)
    for _ in range(90):
        time.sleep(1)
        try:
            if req('GET','/Plugins')[0]==200: break
        except Exception: pass
    time.sleep(5)
mine_pl=lambda:[(x['Version'],x['Status']) for x in req('GET','/Plugins')[1] if x['Name']=='Torvia']
def task(k):
    t=[x for x in req('GET','/ScheduledTasks')[1] if x['Key']==k][0]; req('POST','/ScheduledTasks/Running/'+t['Id']); time.sleep(8)
repo('2.0.0.9','old.zip'); print('repo',req('POST','/Repositories',[{'Name':'T','Url':'http://127.0.0.1:9912/manifest.json','Enabled':True}])[0]); print('install',req('POST',f'/Packages/Installed/Torvia?assemblyGuid={GUID}&version=2.0.0.9')[0]); time.sleep(6); restart(); print(mine_pl()); ok('old version runs',('2.0.0.9','Active') in mine_pl())
key('0'*32,Tags='a,b')
repo('3.0.0','torvia_3.0.0.zip'); time.sleep(1); restart(); task('PluginUpdates'); restart(); print(mine_pl())
ok('automatic update 2.0.0.9 -> 3.0.0',('3.0.0','Active') in mine_pl() and not any(s=='Active' for v,s in mine_pl() if v!='3.0.0'),mine_pl())
c=req('GET',f'/Plugins/{GUID}/Configuration')[1]; ok('settings kept',c['Tags']=='a,b' and c['TmdbApiKey']=='0'*32)
ok('status shows 3.0.0',req('GET','/TorviaSearch/Status')[1].get('version')=='3.0.0',req('GET','/TorviaSearch/Status')[1])
n=len(os.listdir('/tmp/jf/config/plugins')); task('PluginUpdates'); restart(); ok('not installed again and again',('3.0.0','Active') in mine_pl() and len(os.listdir('/tmp/jf/config/plugins'))<=n,(mine_pl(),os.listdir('/tmp/jf/config/plugins')))
key('0'*32,FillPosters=True)
print('libs',lib('Movies','movies','/media/movies'),lib('TV','tvshows','/media/tv')); scan(); req('POST','/Library/Refresh'); scan(); time.sleep(40); I=byname(); print({k:(v['ProviderIds'],tr(v),list(v['ImageTags'])) for k,v in I.items()})
ok('IMDb id only: trailer and poster',tr(I['Imdb One'])==['en_trailer1'] and 'Primary' in I['Imdb One']['ImageTags']); ok('IMDb series',tr(I['Imdb Show'])==['tv_trailer1'] and 'Primary' in I['Imdb Show']['ImageTags'])
ok('ids not changed','Tmdb' not in I['Imdb One']['ProviderIds']); ok('unknown or no id: skipped',not tr(I['Imdb None']) and not I['Imdb None']['ImageTags'])
ok('disable works',req('POST',f'/Plugins/{GUID}/3.0.0/Disable')[0]==204); ok('enable works',req('POST',f'/Plugins/{GUID}/3.0.0/Enable')[0]==204); ok('uninstall works',req('DELETE',f'/Plugins/{GUID}/3.0.0')[0]==204)
print('FAILED:',fails or 'none'); raise SystemExit(bool(fails))
