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
def G(p,l,w=2000,v=5): return dict(file_path='/'+p,iso_639_1=l,width=w,vote_average=v)
IM={ 101:dict(posters=[G('p_ml.png','ml')],backdrops=[G('b_small.png',None,780)],logos=[G('l_ml.png','ml')]),
 102:dict(posters=[G('p_ta.png','ta',v=9),G('p_en.png','en',v=1),G('p_none.png',None,v=10)],backdrops=[G('b_en.png','en',v=9),G('b_none.png',None,v=1)],logos=[G('gone.png','en'),G('l_xx.png','fr')]),
 103:dict(posters=[G('p_own.png','ml')],backdrops=[],logos=[G('l_svg.svg','ml')]),
 107:dict(posters=[G('p_lock.png','ml')],backdrops=[],logos=[]),
 201:dict(posters=[G('p_tv.png','ta')],backdrops=[G('b_tv.png','ta')],logos=[G('l_tv.png','ta')])}
import zlib,struct
def png():
    k=lambda t,d:struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d))
    return b'\x89PNG\r\n\x1a\n'+k(b'IHDR',struct.pack('>IIBBBBB',60,90,8,2,0,0,0))+k(b'IDAT',zlib.compress((b'\0'+b'\x99\x22\x44'*60)*90))+k(b'IEND',b'')
PNG=png(); got=[]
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
        if m and q.get('append_to_response')==['images']:
            mine.append(s.path); i=int(m[2]); code,b=(500,b) if st['mode']=='down' else (200,{'id':i,'original_language':'ml','images':IM.get(i,{'posters':[],'backdrops':[],'logos':[]})})
        d=json.dumps(b).encode()
        if u.path.startswith('/t/p/'):
            f=u.path.split('/')[-1]; got.append(f); code,d=(404,b'x') if f.startswith('gone') else (200,PNG)
            s.send_response(code); s.send_header('Content-Type','image/png'); s.send_header('Content-Length',str(len(d))); s.end_headers(); s.wfile.write(d); return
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
for i in (101,102,103,107): movie(i)
open('/tmp/jf/media/movies/Film103 (2026) [tmdbid-103]/poster.png','wb').write(PNG)
movie(108,'<movie><title>Has Own</title><tmdbid>108</tmdbid><trailer>plugin://plugin.video.youtube/play/?video_id=myown_00001</trailer></movie>')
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

imgs=lambda x:sorted(list(x.get('ImageTags',{}))+(['Backdrop'] if x.get('BackdropImageTags') else []))
def refreshall():
    for v in req('GET','/Library/VirtualFolders')[1]: refresh(v['ItemId'],'recursive=true&metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh')
    time.sleep(60)
c0=req('GET',f'/Plugins/{GUID}/Configuration')[1]; ok('defaults: trailers on, images off',[c0[k] for k in('FillTrailers','FillPosters','FillBackdrops','FillLogos')]==[True,False,False,False])
print('libs',lib('Movies','movies','/media/movies'),lib('TV','tvshows','/media/tv')); scan(); req('POST','/Library/Refresh'); scan(); I=items(); print({k:imgs(v) for k,v in I.items()})
x=req('GET',f"/Users/{uid}/Items/{I[107]['Id']}")[1]; x['LockData']=True; req('POST',f"/Items/{I[107]['Id']}",x)
own=I[103]['ImageTags'].get('Primary'); names={k:v['Name'] for k,v in I.items()}
key('0'*32,FillTrailers=False); refreshall(); I=items(); ok('all off: no lookups, nothing added',not mine and not got and all(not tr(v) for v in I.values()),(mine,got))
key('0'*32,FillTrailers=True); refreshall(); I=items(); ok('trailers only',tr(I[101])==['en_trailer1'] and not got and imgs(I[101])==[],(got,imgs(I[101])))
key('0'*32,FillLogos=True); refreshall(); I=items(); print(got); ok('logos only',imgs(I[101])==['Logo'] and all(g.startswith(('l_','gone')) for g in got),(got,imgs(I[101])))
ok('missing file: next one is used',imgs(I[102])==['Logo'] and 'gone.png' in got and 'l_xx.png' in got); ok('svg logo as png','l_svg.png' in got)
key('0'*32,FillPosters=True,FillBackdrops=True); refreshall(); I=items(); print(got,{k:imgs(v) for k,v in I.items()})
ok('poster, small backdrop and logo filled',imgs(I[101])==['Backdrop','Logo','Primary'] and 'b_small.png' in got)
ok('best choice: English poster, textless backdrop','p_en.png' in got and 'b_none.png' in got and not {'p_ta.png','p_none.png','b_en.png'}&set(got),got)
ok('series',imgs(I[201])==['Backdrop','Logo','Primary']); ok('own poster kept','p_own.png' not in got and I[103]['ImageTags'].get('Primary')==own and own)
ok('locked left alone',imgs(I[107])==[] and 'p_lock.png' not in got); ok('names unchanged',names=={k:v['Name'] for k,v in I.items()})
n=len(got); refreshall(); ok('second refresh downloads nothing',len(got)==n,got[n:])
r=urllib.request.urlopen(B+f"/Items/{I[101]['Id']}/Images/Logo"); ok('image opens',r.status==200 and r.read())
IM[109]=dict(posters=[G('p_new.png','te')],backdrops=[],logos=[]); movie(109); os.system('chmod -R a+rwX /tmp/jf/media'); req('POST','/Library/Refresh'); scan(); time.sleep(35); ok('new movie by itself',imgs(items().get(109,{}))==['Primary'],imgs(items().get(109,{})))
st['mode']='down'; movie(110); os.system('chmod -R a+rwX /tmp/jf/media'); t=time.time(); req('POST','/Library/Refresh'); scan(); ok('TMDB down: scan fine',110 in items() and time.time()-t<60,time.time()-t)
from playwright.sync_api import sync_playwright
with sync_playwright() as pw:
    b=pw.chromium.launch(); pg=b.new_page(viewport={'width':1280,'height':1000}); errs=[]; pg.on('pageerror',lambda e:errs.append(str(e)))
    try:
        pg.goto(B+'/web/'); pg.wait_for_timeout(8000)
        if not pg.locator('#txtManualName').is_visible(): pg.locator('.btnManual').first.click()
        pg.fill('#txtManualName','boss'); pg.fill('#txtManualPassword','pw'); pg.keyboard.press('Enter'); pg.wait_for_timeout(5000)
        name=[p for p in req('GET','/web/ConfigurationPages')[1] if (p.get('PluginId') or '').replace('-','')==GUID.replace('-','')][0]['Name']
        key('0'*32,FillTrailers=False,FillPosters=True,FillBackdrops=False,FillLogos=True)
        pg.goto(B+'/web/#/configurationpage?name='+name); pg.wait_for_selector('#FillTrailers',state='attached',timeout=60000); pg.wait_for_timeout(3000)
        F=('FillTrailers','FillPosters','FillBackdrops','FillLogos'); cur=lambda:[pg.locator('#'+f).is_checked() for f in F]
        ok('page shows the ticks',cur()==[False,True,False,True],cur())
        for f in('FillTrailers','FillPosters'): pg.locator('#'+f).evaluate('e=>e.click()')
        pg.locator('#PhoenicxTorBoxForm button[type=submit]').evaluate('e=>e.click()'); pg.wait_for_timeout(2500); z=req('GET',f'/Plugins/{GUID}/Configuration')[1]
        ok('page saves the ticks',[z[f] for f in F]==[True,False,False,True] and z['TmdbApiKey']=='0'*32,[z[f] for f in F]); ok('no script errors',not errs,errs)
    except Exception as e: ok('page test',False,e)
    b.close()
print('FAILED:',fails or 'none'); raise SystemExit(bool(fails))
