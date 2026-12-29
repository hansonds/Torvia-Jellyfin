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
def G(p,l,v=5,c=10,w=2000): return dict(file_path='/'+p,iso_639_1=l,width=w,height=3000,aspect_ratio=0.667,vote_average=v,vote_count=c)
def S3(n): return dict(posters=[G(n+'p_en.png','en',5,9),G(n+'p_ml.png','ml',8,40),G(n+'p_one.png','ta',10,1),G(n+'p_ja.png','ja',9.9,99)],backdrops=[G(n+'b_none.png',None,5,5),G(n+'b_ml.png','ml',7,30)],logos=[G(n+'l_en.png','en',5,5),G(n+'l_ml.png','ml',7,20)])
LANG={401:'ml',402:'ko',403:'ml',404:'ta',405:'ml',406:'en',407:'ml',202:'hi'}
IM={k:S3(str(k)) for k in LANG}
IM[404]['posters']=[G('404p_ja.png','ja',9,9),G('404p_en.png','en',2,20)]
import zlib,struct
def png():
    k=lambda t,d:struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d))
    return b'\x89PNG\r\n\x1a\n'+k(b'IHDR',struct.pack('>IIBBBBB',60,90,8,2,0,0,0))+k(b'IDAT',zlib.compress((b'\0'+b'\x99\x22\x44'*60)*90))+k(b'IEND',b'')
import hashlib
PNG=png(); got=[]; srv_=set()
def pic(f):
    c=hashlib.md5(f.encode()).digest()[:3]; k=lambda t,d:struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d))
    return b'\x89PNG\r\n\x1a\n'+k(b'IHDR',struct.pack('>IIBBBBB',60,90,8,2,0,0,0))+k(b'IDAT',zlib.compress((b'\0'+c*60)*90))+k(b'IEND',b'')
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
        if u.path=='/3/configuration': code,b=200,{'images':dict(base_url='http://image.tmdb.org/t/p/',secure_base_url='https://image.tmdb.org/t/p/',poster_sizes=['w500','original'],backdrop_sizes=['w500','original'],logo_sizes=['w500','original'],profile_sizes=['original'],still_sizes=['original']),'change_keys':[]}
        elif m and not il and int(m[2]) in LANG:
            i=int(m[2]); t='name' if m[1]=='tv' else 'title'
            if q.get('append_to_response')==['images']: mine.append(s.path)
            code,b=200,{'id':i,t:'Title %d'%i,'original_'+t:'Title %d'%i,'original_language':LANG[i],'overview':'o','genres':[],'images':IM[i]}
        d=json.dumps(b).encode()
        if u.path.startswith('/t/p/'):
            f=u.path.split('/')[-1]; got.append(f); code,d=(404,b'x') if f.startswith('gone') else (200,pic(f))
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
for i in (401,402,404,406): movie(i)
movie(403); open('/tmp/jf/media/movies/Film403 (2026) [tmdbid-403]/poster.png','wb').write(pic('mine'))
p='/tmp/jf/media/tv/Show (2026) [tmdbid-202]/Season 01'; os.makedirs(p); open(p+'/Show S01E01.strm','w').write('http://127.0.0.1:1/y.mkv')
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


def img(x,t):
    n=urllib.request.urlopen(B+f"/Items/{x['Id']}/Images/{t}").read(); L=['mine']+[g['file_path'][1:] for v in IM.values() for k in v.values() for g in k]
    return ([f for f in L if pic(f)==n] or ['?'])[0]
def tri(x): return [img(x,t) if (x['ImageTags'].get(t) or (t=='Backdrop' and x.get('BackdropImageTags'))) else None for t in('Primary','Backdrop','Logo')]
def show(I): print({k:tri(v) for k,v in I.items()})
def settle(n): time.sleep(n)
T=dict(FillPosters=True,FillBackdrops=True,FillLogos=True)
c0=req('GET',f'/Plugins/{GUID}/Configuration')[1]; ok('default: best rated on, pictures off',c0['FillBestRated'] is True and not c0['FillPosters'])
key('0'*32,FillBestRated=False,**T)
print('libs',lib('Movies','movies','/media/movies'),lib('TV','tvshows','/media/tv')); scan(); req('POST','/Library/Refresh'); scan(); settle(50); I=items(); show(I)
ok('tick off: Jellyfin choice stays (English)',tri(I[401])==['401p_en.png','401b_none.png','401l_en.png'],tri(I[401]))
key('0'*32,FillBestRated=True)
def allref(q):
    for v in req('GET','/Library/VirtualFolders')[1]: refresh(v['ItemId'],'recursive=true&metadataRefreshMode=FullRefresh&imageRefreshMode=FullRefresh'+q)
    settle(65)
n=len(got); allref(''); I=items(); ok('existing, normal refresh: nothing replaced',tri(I[401])==['401p_en.png','401b_none.png','401l_en.png'] and len(got)==n,(tri(I[401]),got[n:]))
tag=I[401]['ImageTags']['Primary']; allref('&replaceAllImages=true'); I=items(); show(I)
ok('replace existing: Indian title gets best rated',tri(I[401])==['401p_ml.png','401b_ml.png','401l_ml.png'],tri(I[401])); ok('apps see a new picture',I[401]['ImageTags']['Primary']!=tag); ok('still one backdrop',len(I[401]['BackdropImageTags'])==1,I[401]['BackdropImageTags'])
ok('Korean and English titles stay English',tri(I[402])==['402p_en.png','402b_none.png','402l_en.png'] and tri(I[406])==['406p_en.png','406b_none.png','406l_en.png'],(tri(I[402]),tri(I[406])))
ok('Japanese poster only as last resort',tri(I[404])[0]=='404p_en.png',tri(I[404])); ok('Hindi series',tri(I[202])==['202p_ml.png','202b_ml.png','202l_ml.png'],tri(I[202]))
ok('own poster file kept',tri(I[403])[0]=='mine',tri(I[403]))
allref(''); ok('stays after a later refresh',tri(items()[401])==['401p_ml.png','401b_ml.png','401l_ml.png'])
movie(405); movie(407); open('/tmp/jf/media/movies/Film407 (2026) [tmdbid-407]/poster.png','wb').write(pic('mine')); os.system('chmod -R a+rwX /tmp/jf/media'); req('POST','/Library/Refresh'); scan(); settle(50); I=items(); show({k:I[k] for k in(405,407)})
ok('new Indian movie: best rated by itself',tri(I[405])==['405p_ml.png','405b_ml.png','405l_ml.png'],tri(I[405])); ok('new movie with own poster: kept, rest best rated',tri(I[407])==['mine','407b_ml.png','407l_ml.png'],tri(I[407]))
key('0'*32,FillPosters=False,FillBackdrops=False); movie(408); LANG[408]='te'; IM[408]=S3('408'); os.system('chmod -R a+rwX /tmp/jf/media'); req('POST','/Library/Refresh'); scan(); settle(50); I=items(); ok('only ticked kinds change',tri(I[408])==['408p_en.png','408b_none.png','408l_ml.png'],tri(I[408]))
from playwright.sync_api import sync_playwright
with sync_playwright() as pw:
    b=pw.chromium.launch(); pg=b.new_page(viewport={'width':1280,'height':1000}); errs=[]; pg.on('pageerror',lambda e:errs.append(str(e)))
    try:
        pg.goto(B+'/web/'); pg.wait_for_timeout(8000)
        if not pg.locator('#txtManualName').is_visible(): pg.locator('.btnManual').first.click()
        pg.fill('#txtManualName','boss'); pg.fill('#txtManualPassword','pw'); pg.keyboard.press('Enter'); pg.wait_for_timeout(5000)
        name=[p for p in req('GET','/web/ConfigurationPages')[1] if (p.get('PluginId') or '').replace('-','')==GUID.replace('-','')][0]['Name']
        key('0'*32,FillTrailers=False,FillPosters=True,FillBackdrops=False,FillLogos=True,FillBestRated=False)
        pg.goto(B+'/web/#/configurationpage?name='+name); pg.wait_for_selector('#FillTrailers',state='attached',timeout=60000); pg.wait_for_timeout(3000)
        F=('FillTrailers','FillPosters','FillBackdrops','FillLogos','FillBestRated'); cur=lambda:[pg.locator('#'+f).is_checked() for f in F]
        ok('page shows the ticks',cur()==[False,True,False,True,False],cur())
        for f in('FillTrailers','FillPosters','FillBestRated'): pg.locator('#'+f).evaluate('e=>e.click()')
        pg.locator('#PhoenicxTorBoxForm button[type=submit]').evaluate('e=>e.click()'); pg.wait_for_timeout(2500); z=req('GET',f'/Plugins/{GUID}/Configuration')[1]
        ok('page saves the ticks',[z[f] for f in F]==[True,False,False,True,True] and z['TmdbApiKey']=='0'*32,[z[f] for f in F]); ok('no script errors',not errs,errs)
    except Exception as e: ok('page test',False,e)
    b.close()
print('FAILED:',fails or 'none'); raise SystemExit(bool(fails))
