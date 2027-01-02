# Monitoring: logs, costuri și activitatea echipei

În **Monitoring**, **Logs** afișează erorile Grafana direct în Prism. **Development Costs** citește registrul local PostgreSQL. Poți alege ultimele 7, 30 sau 90 de zile și vedea apelurile IBM, tokenurile raportate, estimările pe model și pe feature și apelurile recente. Fără tarif salvat, cele șase modele din selector folosesc automat [tarifele publice OpenAI Standard](https://developers.openai.com/api/docs/pricing#standard), verificate la 18 decembrie 2026, cu pragul de context lung aplicat per apel unde există. Ele sunt repere, iar estimarea nu scade discounturile de cache. Managerul poate salva tarife contractuale fixe input/output în USD per milion de tokenuri la **Configure model rates**; acestea au prioritate și recalculează estimările istorice. Apelurile noi se înregistrează individual, inclusiv reîncercările. Dinainte de activarea registrului se afișează doar conversațiile salvate care conțin metadate de model. Testul global al profilului IBM și apelurile făcute în afara Prism nu intră în totalul proiectului.

Grafana OSS `13.4.0` rulează la [http://127.0.0.1:3000/](http://127.0.0.1:3000/). Serverul oficial `mcp-grafana` `2.7.0` rulează separat la `http://127.0.0.1:8000/mcp` (Streamable HTTP). Ambele porturi sunt publicate numai pe loopback. Conturile, tokenurile și dashboardurile Grafana rămân în volumul Podman `prism-grafana-local-data` la oprire. Grafana, serverul MCP și Loki pentru Monitoring fac parte din [pornirea standard a demo-ului Prism](demo-local.md).

## Team Activity

**Monitoring → Team Activity** folosește evenimentele și observațiile salvate de Prism, fără Grafana sau IBM. Alege intervalul de 7, 30 sau 90 de zile. Managerul poate filtra activitatea pe dezvoltator și tip, pe un proiect sau pe proiectele pe care le administrează. Developerul vede propriul raport, **My activity**.

Raportul numără feature-uri propuse, PR-uri asociate deschise sau integrate, review-uri și verificări manuale. Deschide detaliile pentru sursă și revizie. În **Team delivery settings**, Managerul poate lega explicit identitatea GitHub de un membru. Un PR neasociat unui feature sau un cont neatribuit nu dovedește contribuția unei persoane. Raportul măsoară evenimente înregistrate, nu productivitate sau ore lucrate.

## Pornire și autentificare

Pentru dashboardurile de pe stația demo, folosește contul Grafana **Viewer** provisionat de operator. Acesta este separat de conturile Prism și nu este creat automat pe o instalare Grafana nouă.

Pentru o instalare nouă sau pentru operații administrative, folosește contul `admin`. Din rădăcina repo-ului, cu mașina Podman rootless pornită:

```powershell
powershell.exe -NoProfile -File .\infra\grafana-local.ps1 -Action Start
powershell.exe -NoProfile -File .\infra\grafana-local.ps1 -Action CopyInitialPassword
```

Autentifică-te în Grafana ca `admin`, cu parola inițială copiată în clipboard, apoi setează o parolă nouă în Grafana. Comanda de copiere nu afișează parola și este utilă doar înainte de schimbarea ei. Pentru starea containerelor folosește `-Action Status`; pentru oprire, `-Action Stop`.

## Conectare în Prism

1. În Grafana, mergi la **Administration → Users and access → Service accounts → Add service account**. Creează un cont cu rol **Viewer**.
2. În contul creat, alege **Add service account token** și setează o expirare. Copiază tokenul afișat de Grafana.
3. Ca Manager, deschide [Connectivity → Grafana MCP](https://localhost:5081/settings/mcp?provider=grafana). Alege **Set up Grafana token → Verify and save token**. Prism verifică `search_dashboards` prin MCP și stochează tokenul cu Windows DPAPI. Un răspuns valid cu zero dashboarduri este o conectare reușită.

Prism [reverifică automat conexiunea](conectivitate.md#reverificarea-github-grafana-și-penpot) la citirea statusului, inclusiv după restart. **Check Grafana MCP** reface proba manual. **Disconnect** elimină tokenul din Prism; revocarea lui se face în Grafana. Într-un alt client MCP, configurează `http://127.0.0.1:8000/mcp` cu transport Streamable HTTP și antetul `X-Grafana-Service-Account-Token`, furnizat din stocarea de secrete a clientului.

Conexiunea de bază este pentru citirea dashboardurilor. Pentru **New project → Create Grafana folder**, conectează un cont de serviciu cu permisiune de creare la rădăcină (de exemplu **Editor**, dacă politica locală permite). Prism verifică dreptul înainte de submit, creează și confirmă folderul prin API-ul HTTP local Grafana și salvează linkul. Nu configurează automat datasource-uri sau dashboarduri pentru proiectul nou. Endpointurile Prism pentru credențiale sunt sub `/api/v1/mcp/grafana`, numai pentru Manager.

În **New project**, **Ready · Grafana organization #…** confirmă că tokenul salvat are dreptul de a crea folderul. **Create project** creează folderul, iar **Project integrations** afișează linkul după confirmare. Dacă butonul rămâne dezactivat, consultă lista de condiții rămasă în formular. Verificarea GitHub sau alegerea unei echipe Penpot nu ascunde rezultatul Grafana.

**Verificat live:** health pentru Grafana și MCP, autentificarea administratorului inițial și căutarea prin MCP cu token Viewer temporar. În Chrome, pe o instanță Prism izolată, formularul a respins tokenul invalid și a confirmat verificarea, salvarea protejată, reverificarea și deconectarea. Un cont Developer a primit `403` la status. Contul Grafana de test a fost eliminat după probă.

## Demo Monitoring · DishRating

Pornește stiva cu ID-ul real al proiectului din [configurația locală](demo-local.md#1-pornește-podman-penpot-și-grafana). În procesul Prism, `Monitoring__ProjectId` trebuie să corespundă cu `AppPreview__ProjectId`; poți seta aceleași valori în configurația privată (`Monitoring:ProjectId` și `AppPreview:ProjectId`). Scriptul pornește Loki, adaugă sursa și dashboardul local și limitează interogările Loki MCP la proiectul ales. Prism refolosește tokenul deja salvat dacă există; readiness-ul Grafana/MCP/Loki nu confirmă acel token sau o citire de loguri.

Dacă Grafana și Loki răspund dar serverul MCP se oprește cu `invalid --loki-enforced-matchers`, rulează din nou `-Action Start` cu scriptul actualizat și același proiect. Scriptul recreează containerul MCP cu formatul corect al argumentului LogQL, păstrând filtrul pe proiect și volumele Grafana și Loki. Nu elimina filtrul pentru a obține un health verde.

În **App preview**, folosește **Restart from main** pentru aplicarea demonstrației la buildul local. **Monitoring demo** este injectat de Prism numai în preview-ul local. **Trigger demo error** răspunde cu `HTTP 500`, iar **Trigger demo warning** și **Trigger demo info** răspund cu `HTTP 200`. Fiecare buton afișează ID-ul evenimentului.

**Monitoring → Logs** încarcă automat ultimele 30 de minute și marchează **Error** cu roșu, **Warning** cu galben și **Info** cu albastru. Poți selecta și 5 minute, 15 minute sau o oră. Intervalul și severitatea rămân în URL. **Error** cere direct cele mai recente erori din Loki, astfel încât alte severități să nu ocupe limita de 10 linii; **Warning**, **Info**, căutarea și ordinea filtrează rezultatele încărcate. Extinde un rând pentru endpoint, ID, oră UTC, etichete și linia completă citită din Loki. **Refresh logs** recitește intervalul. **Open Grafana dashboard** și **Open query in Grafana Explore** rămân disponibile pentru investigații în Grafana.

În **Ask Prism**, scrie „Ce erori sunt în aplicație?”. Răspunsul afișează logurile citite prin MCP, LogQL și intervalul UTC. Cardul albastru **Deschide în Prism Monitoring** recitește logurile cu aceeași durată și severitate; cardul portocaliu **Deschide în Grafana Explore** deschide într-o filă nouă interogarea cu intervalul absolut din răspuns. Citirea pornește de la 30 de minute și maximum 10 rezultate. Poți continua cu „Și în ultima oră?” sau „Verifică din nou”. Logurile nu sunt trimise la IBM.

Doar evenimentele sintetice cu identificator valid sunt colectate din logul preview-ului de proiect. Prism trimite către Loki un mesaj fix, un ID și ora; logurile brute ale containerului și stack trace-urile nu sunt colectate. Autentificarea în Grafana este separată pentru dashboard și Explore. Demo-ul nu face modificări în repo-ul GitHub DishRating.

**Verificat live:** în Chrome, butonul a returnat `HTTP 500`, iar același ID a apărut în **Monitoring** și în conversația **Ask Prism** pe o instanță Prism cu PostgreSQL izolat. Linkul Explore păstrează interogarea LogQL și intervalul absolut de 30 de minute. Endpointul de sănătate DishRating a rămas disponibil. Înainte de declanșare, aceeași interogare a returnat o listă goală.

**Verificarea listei din Prism:** 37/37 teste Chrome cu API simulat, inclusiv extinderea de la tastatură, căutarea, sortarea, refresh și afișarea pe ecran îngust. Separat, Chrome a verificat pe o instanță Prism cu PostgreSQL izolat și Grafana MCP local real încărcarea automată, căutarea după ID, linia Loki din detalii și intervalul de o oră. API-ul a respins intervalul nepermis cu `400` și cererea pentru un proiect străin cu `404`.

**Verificarea severităților:** Chrome a apăsat cele trei butoane în preview-ul DishRating reconstruit pe același commit. Grafana MCP local a returnat aceleași trei ID-uri cu nivelurile `error`, `warning` și `info`; citirea folosită de Ask Prism a returnat doar erori. Un test Chrome cu API simulat a verificat separat culorile și filtrul **Severity** din Prism.

**Verificarea întrebărilor în chat:** în Chrome, întrebarea „vreau sa stiu ce erori sunt in app noastra?” a returnat exact ID-ul unei erori sintetice `HTTP 500` din preview, prin Grafana MCP și Loki locale. Au fost verificate selectorul numai pentru erori, intervalul și linkul Explore, persistența după reload și continuarea la 60 și 15 minute. Instanța Prism a folosit PostgreSQL izolat și un profil IBM simulat; citirea Grafana nu a apelat modelul.
