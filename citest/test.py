import json,time,threading,re,os,ssl,base64,urllib.request,urllib.error,http.server,socketserver
from urllib.parse import urlparse,parse_qs
B='http://127.0.0.1:8096'; GUID='d793e3f9-364f-4640-9ebb-7c807bfcb90e'; fails=[]
def ok(n,c,i=''):
    print(('PASS ' if c else 'FAIL ')+n,'' if c else '=> '+str(i)[:500])
    if not c: fails.append(n)
G=1<<30
def item(i,name,files,tags,**k): return dict(id=i,hash=('%040x'%i),name=name,tags=tags,download_finished=True,download_present=True,cached=True,progress=1,files=[dict(id=n,name=name+'/'+f,short_name=f,size=s,mimetype='') for n,(f,s) in enumerate(files)],**k)
LONG='മലയാളം'*30
TB={'torrents':[
 item(1,'Leo (2023)',[('Leo.2023.1080p.WEB-DL.x264.mkv',2*G),('Leo.2023.1080p.WEB-DL.x264.en.srt',5000)],['movies']),
 item(2,'Big.Film.2019.720p.DD5.1x264',[('Big.Film.2019.720p.DD5.1x264.mkv',G)],['movies']),
 item(3,'Paatal Lok S01',[('Paatal.Lok.S01E01.mkv',G),('Paatal.Lok.S01E02.mkv',G)],['tv-shows']),
 item(4,'Only One (2020)',[('Only.One.2020.1080p.mkv',G)],['cinema']),
 item(5,LONG+' (2021)',[(LONG+'.2021.mkv',G)],['movies']),
 item(6,'Odd.S०१E०२',[('Odd S०१.mkv',G)],['movies']),
 item(7,'No Tag Film (2018)',[('No.Tag.Film.2018.mkv',G)],[])],
 'usenet':[item(11,'Usenet Film (2017)',[('Usenet.Film.2017.mkv',G)],['movies'])],'webdl':[]}
st={'usenet':'ok','torrents':'ok','dl':'ok','edit':'ok'}; nid=[100]; log=[]
class H(http.server.BaseHTTPRequestHandler):
    protocol_version='HTTP/1.1'
    def log_message(s,*a): pass
    def out(s,code,b,ct='application/json'):
        d=b if isinstance(b,bytes) else json.dumps(b).encode()
        try: s.send_response(code); s.send_header('Content-Type',ct); s.send_header('Content-Length',str(len(d))); s.end_headers(); s.wfile.write(d)
        except OSError: pass
    def do_POST(s):
        if 'chunked' in (s.headers.get('Transfer-Encoding') or ''):
            b=b''
            while True:
                n=int(s.rfile.readline().strip() or b'0',16); b+=s.rfile.read(n); s.rfile.readline()
                if n==0: break
        else: b=s.rfile.read(int(s.headers.get('Content-Length') or 0))
        s.go(b)
    do_PUT=do_POST
    def do_GET(s): s.go(b'')
    def go(s,body):
        u=urlparse(s.path); q={k:v[0] for k,v in parse_qs(u.query).items()}; h=s.headers.get('Host','')
        log.append((h,s.path.split('?')[0]))
        if 'themoviedb' in h or 'tmdb' in h:
            m=re.fullmatch(r'/3/(movie|tv)/(\d+)',u.path)
            if m: return s.out(200,{'id':int(m[2]),'title':'Added Film','original_title':'Added Film','original_language':'en','release_date':'2024-01-01','external_ids':{'imdb_id':'tt7777777'},'genres':[],'images':{},'videos':{'results':[]},'overview':'o'})
            return s.out(404,{'status_code':34})
        if h.startswith('cdn.'): return s.out(200,b'x'*2000000,'video/x-matroska')
        p=u.path.replace('/v1/api/','')
        if p=='user/me': return s.out(200,{'success':True,'data':{'email':'a@b.c','plan':2}})
        k=p.split('/')[0]
        if p.endswith('/mylist'):
            if 'id' in q:
                r=[t for t in TB[k] if t['id']==int(q['id'])]
                return s.out(200,{'success':True,'data':r[0]}) if r else s.out(404,{'success':False,'error':'ITEM_NOT_FOUND','detail':'not found'})
            if st.get(k)=='hang': time.sleep(75); return s.out(200,{'success':True,'data':TB[k]})
            if st.get(k)=='down': return s.out(500,{'success':False,'detail':'maintenance'})
            return s.out(200,{'success':True,'data':TB[k]})
        if p.endswith('/requestdl'):
            if st['dl']=='hang': time.sleep(75)
            return s.out(200,{'success':True,'data':'https://cdn.torbox.app/f/%s'%(q.get('torrent_id') or q.get('usenet_id'))})
        if p=='torrents/checkcached': return s.out(200,{'success':True,'data':{x:{'size':G} for x in q['hash'].split(',')}})
        if p=='torrents/createtorrent':
            nid[0]+=1; hs=re.search(rb'btih:([0-9a-f]{40})',body); t=item(nid[0],'Added Film (2024)',[('Added.Film.2024.1080p.mkv',G)],[]); t['hash']=hs[1].decode(); TB['torrents'].append(t)
            return s.out(200,{'success':True,'data':{'torrent_id':nid[0]}})
        if p=='torrents/edittorrent':
            j=json.loads(body)
            if st['edit']=='slow': time.sleep(6)
            for t in TB['torrents']:
                if t['id']==j['torrent_id']: t['tags']=j['tags']
            return s.out(200,{'success':True})
        if p=='torrents/controltorrent':
            j=json.loads(body); TB['torrents'][:]=[t for t in TB['torrents'] if t['id']!=j['torrent_id']]; return s.out(200,{'success':True})
        s.out(404,{'success':False,'detail':'?'})
class S(socketserver.ThreadingMixIn,http.server.HTTPServer): daemon_threads=True
srv=S(('127.0.0.1',443),H); c=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); c.load_cert_chain('/tmp/c.pem','/tmp/k.pem'); srv.handle_error=lambda *a:None; srv.socket=c.wrap_socket(srv.socket,server_side=True); threading.Thread(target=srv.serve_forever,daemon=True).start()
tok=None
class NR(urllib.request.HTTPRedirectHandler):
    def redirect_request(self,*a): return None
op=urllib.request.build_opener(NR)
def req(m,p,body=None,to=200,client='Test'):
    a=f'MediaBrowser Client="{client}", Device="t", DeviceId="t", Version="1"'+(f', Token="{tok}"' if tok else '')
    r=urllib.request.Request(B+p if p.startswith('/') else p,method=m,data=None if body is None else json.dumps(body).encode(),headers={'Authorization':a,'Content-Type':'application/json'})
    try: x=op.open(r,timeout=to)
    except urllib.error.HTTPError as e: x=e
    req.h=x.headers; d=x.read()
    try: d=json.loads(d)
    except Exception: d=d.decode('utf8','replace')
    return x.status if hasattr(x,'status') else x.code,d
for _ in range(120):
    time.sleep(1)
    try:
        if req('GET','/Startup/User')[0]==200: break
    except Exception: pass
print('Jellyfin',req('GET','/System/Info/Public')[1]['Version'])
req('POST','/Startup/Configuration',{'UICulture':'en-US','MetadataCountryCode':'US','PreferredMetadataLanguage':'en'}); req('POST','/Startup/User',{'Name':'boss','Password':'pw'}); req('POST','/Startup/Complete')
d=req('POST','/Users/AuthenticateByName',{'Username':'boss','Pw':'pw'})[1]; tok=d['AccessToken']; uid=d['User']['Id']
def cfg(**kw):
    x=req('GET',f'/Plugins/{GUID}/Configuration')[1]; x.update(kw); assert req('POST',f'/Plugins/{GUID}/Configuration',x)[0]==204
sc=req('GET','/System/Configuration')[1]; sc['LibraryMonitorDelay']=3; req('POST','/System/Configuration',sc)
cfg(TorBoxApiKey='k',TmdbApiKey='0'*32)
def status(): return req('GET','/PhoenicxTorBox/Status')[1]['last']
def g(o,k): return o.get(k,o.get(k[0].lower()+k[1:]))
def sync(w=170):
    a=g(status(),'FinishedUtc'); req('POST','/PhoenicxTorBox/Sync'); t=time.time()
    while time.time()-t<w:
        time.sleep(1); s=status()
        if g(s,'FinishedUtc')!=a: time.sleep(16); return s
    print('sync did not finish'); return status()
R='/tmp/jf/config/torvia'
def strm(): return sorted(os.path.join(a,f)[len(R)+1:] for a,_,F in os.walk(R) for f in F if f.endswith('.strm'))
def names(): return sorted(re.sub(r' \(\d{4}\).*','',x['Path'].split('/')[-1]) for x in req('GET',f'/Items?userId={uid}&recursive=true&includeItemTypes=Movie,Series&fields=Path')[1]['Items'])
s=sync(); print(g(s,'Message')); F=strm(); print(F)
ok('sync works although one name is too long and one has odd digits',g(s,'Ok') and any('Leo (2023)' in f for f in F),g(s,'Message'))
ok('DD5.1x264 is a movie',any(f.startswith('Tags/movies/Big Film (2019)') for f in F),[f for f in F if 'Big' in f])
ok('subtitle there',os.path.exists(R+'/Tags/movies/Leo (2023)/Leo (2023).en.srt'))
def lib(n,t,p): return req('POST',f'/Library/VirtualFolders?name={n}&collectionType={t}&refreshLibrary=false',{'LibraryOptions':{'Enabled':True,'PathInfos':[{'Path':p}]}})[0]
if any('Leo' in f for f in F):
    for a in [('Mov','movies','/config/torvia/Tags/movies'),('Cin','movies','/config/torvia/Tags/cinema'),('Tv','tvshows','/config/torvia/Tags/tv-shows'),('Un','movies','/config/torvia/Movies')]: lib(*a)
else: # old version: carry on without the names that stop it
    TB['torrents'][:]=[t for t in TB['torrents'] if t['id'] not in (5,6)]; s=sync(); F=strm(); print(g(s,'Message'))
    for a in [('Mov','movies','/config/torvia/Tags/movies'),('Cin','movies','/config/torvia/Tags/cinema'),('Tv','tvshows','/config/torvia/Tags/tv-shows'),('Un','movies','/config/torvia/Movies')]: lib(*a)
req('POST','/Library/Refresh'); time.sleep(40); s=sync(); n=names(); print(n); ok('all in Jellyfin',{'Leo','Only One','Usenet Film','No Tag Film','Paatal Lok'}<=set(n),n)
I={re.sub(r' \(\d{4}\).*','',x['Path'].split('/')[-1]):x for x in req('GET',f'/Items?userId={uid}&recursive=true&includeItemTypes=Movie&fields=Path')[1]['Items']}
leo=I['Leo']['Id']
a,b=req('POST',f'/Items/{leo}/PlaybackInfo?userId={uid}',{},client='Jellyfin Web'); ms=b['MediaSources'][0]; ok('web gets the play link',a==200 and '/PhoenicxTorBox/Play/t/1/0' in ms['Path'] and ms['IsRemote'],ms)
a,_=req('GET',ms['Path']); ok('play link goes to TorBox',a==302 and 'cdn.torbox.app' in req.h['Location'],a)
a,_=req('GET',f'/Videos/{leo}/stream?static=true&mediaSourceId={leo}'); ok('apps are redirected',a==302 and 'cdn.torbox.app' in (req.h['Location'] or ''),a)
a,_=req('GET',ms['Path'][:-3]+'zzz'); ok('wrong signature refused',a==404,a)
# order of the tag spelling
TB['torrents'].insert(0,item(8,'New Case (2022)',[('New.Case.2022.mkv',G)],['Movies'])); s=sync(); F=strm(); ok('new title shows up without a library scan','New Case' in names(),names())
ok('tag folder keeps its spelling',os.path.isdir(R+'/Tags/movies') and not os.path.isdir(R+'/Tags/Movies') and any('Tags/movies/New Case' in f for f in F),F)
# usenet list down / slow
for m in ('down','hang'):
    st['usenet']=m; s=sync(); ok(f'usenet {m}: its film stays, sync ok',g(s,'Ok') and any('Usenet Film' in f for f in strm()) and 'Usenet Film' in names(),(s,strm())); st['usenet']='ok'
    if not any('Usenet Film' in f for f in strm()): sync()
TB['usenet'].clear(); s=sync(); ok('usenet film deleted: gone',not any('Usenet Film' in f for f in strm()) and 'Usenet Film' not in names(),names())
# torrents hang
st['torrents']='hang'; s=sync(); st['torrents']='ok'; ok('TorBox too slow: clear message, counts kept',not g(s,'Ok') and 'in time' in g(s,'Message') and g(s,'Movies')>0 and g(s,'Tags'),s); s=sync(); ok('works again',g(s,'Ok'),s)
# last title of a tag
TB['torrents'][:]=[t for t in TB['torrents'] if t['id']!=4]; s=sync(); ok('last title of a tag leaves Jellyfin',g(s,'Ok') and 'Only One' not in names(),names())
print('cinema folder',os.path.isdir(R+'/Tags/cinema') and os.listdir(R+'/Tags/cinema'))
TB['torrents'].append(item(4,'Only One (2020)',[('Only.One.2020.1080p.mkv',G)],['cinema'])); s=sync(); ok('and comes back',g(s,'Ok') and 'Only One' in names(),names())
# wrong title with an id in the folder name
AH='ab'*20
a,r=req('POST','/TorviaSearch/AddOwn',{'magnet':'magnet:?xt=urn:btih:'+AH,'type':'movie','tmdbId':777,'tag':'movies'}); ok('own magnet added',a==200 and r['ok'],r); time.sleep(3); s=sync(); s=sync()
f=[x for x in strm() if 'Added Film' in x]; ok('folder has the id',f and '[tmdbid-777]' in f[0],f)
x=[x for x in req('GET',f'/Items?userId={uid}&recursive=true&includeItemTypes=Movie&fields=Path,ProviderIds')[1]['Items'] if 'tmdbid-777' in x.get('Path','')][0]
def title(): return req('GET',f"/Items/{x['Id']}?userId={uid}")[1]
def rename(v):
    t=title(); t['Name']=v; return req('POST','/Items/'+x['Id'],t)[0]
rename('www.1TamilMV.style | Added Film'); time.sleep(8); ok('site name replaced by the clean title',title()['Name']=='Added Film',title()['Name'])
rename('Added Film (2024) [tmdbid-777]'); time.sleep(8); ok('title with the id is repaired',title()['Name']=='Added Film',title()['Name'])
# double tap, then deleted on TorBox itself
b={'magnet':'magnet:?xt=urn:btih:'+AH,'type':'movie','tmdbId':777,'tag':'movies'}; c0=nid[0]
a,r=req('POST','/TorviaSearch/AddOwn',b); ok('double tap: no second add',nid[0]==c0 and 'already added' in r['message'],r)
p='/tmp/jf/config/data/torvia-search/adds.json'; print('record age test via restart')
os.system('docker stop jf >/dev/null'); j=json.load(open(p)); j[0]['When']='2026-01-01T00:00:00Z'; json.dump(j,open(p,'w')); os.system('chmod 666 '+p+'; docker start jf >/dev/null')
for _ in range(90):
    time.sleep(1)
    try:
        if req('GET','/PhoenicxTorBox/Status')[0]==200: break
    except Exception: pass
time.sleep(15)
a,r=req('POST','/TorviaSearch/AddOwn',b); ok('still in TorBox: no second add',nid[0]==c0 and 'already added' in r['message'],r)
TB['torrents'][:]=[t for t in TB['torrents'] if t['hash']!=AH]
a,r=req('POST','/TorviaSearch/AddOwn',b); ok('deleted on TorBox: can be added again',nid[0]==c0+1 and r['ok'],r)
# the app gives up while tagging
st['edit']='slow'; b2=dict(b,magnet='magnet:?xt=urn:btih:'+'cd'*20)
try: req('POST','/TorviaSearch/AddOwn',b2,to=2)
except Exception as e: print('gave up:',type(e).__name__)
time.sleep(12); st['edit']='ok'; t=[t for t in TB['torrents'] if t['hash']=='cd'*20]; n=len(req('GET','/TorviaSearch/Adds')[1]['items'])
ok('app gave up: tagged and in the list',t and t[0]['tags']==['movies'] and n==2,(t and t[0]['tags'],n))
# TorBox link too slow: Jellyfin's own way instead of an error
st['dl']='hang'; time.sleep(1); big=I['No Tag Film']['Id']; t0=time.time()
try: a,_=req('GET',f'/Videos/{big}/stream?static=true&mediaSourceId={big}',to=280)
except Exception as e: a=repr(e)
print('answer',a,'after %ds'%(time.time()-t0)); st['dl']='ok'
print('FAILED:',fails or 'none'); raise SystemExit(bool(fails))
