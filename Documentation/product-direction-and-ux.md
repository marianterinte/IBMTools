# DEV PRISM AI — direcție de produs și idei de UX

**Decizia de produs:** Project Chat este punctul de intrare într-un proiect, iar Feature Explorer păstrează sursele, deciziile și rezultatele. Poți începe cu „Ce ar trebui să schimb ca să acceptăm jumătăți de stea?”, poți reveni cu „Păstrează varianta de mai devreme”, iar când ai o cerință clară, aceeași conversație duce spre un issue și un draft PR trasabile. GitHub sau Azure DevOps rămâne autoritatea pentru issue-uri, Git pentru cod, Figma pentru design, iar Prism ține legăturile și deciziile locale.

## Ce există azi

| Zonă | Disponibil acum | Ce lipsește pentru experiența dorită |
|---|---|---|
| Conversație | **Send** folosește modelul IBM OpenCode configurat și istoricul recent al sesiunii. **Draft work item** cere o propunere structurată; căutarea locală se deschide separat. | Probă live în română cu profilul aprobat, streaming dacă modelul îl suportă și memorie pentru conversațiile mai lungi. |
| Context de proiect | Din chat se poate cere manual un preview MCP pentru o sursă salvată. Preview-ul nu intră în contextul AI. | Modelul să poată cere o citire autorizată și să răspundă pe baza rezultatului. Pentru Figma, un status de tip „frame response received” nu este încă un context utilizabil. Un GitHub Projects board nu este acces la fișierele din repo. |
| Livrare | Propunerea poate salva un work item local. Handoff-ul GitHub pregătește text și linkuri pentru issue, implementare și draft PR manual. | Creare/verificare issue, implementare izolată, diff și verificări reale, publicarea aprobată a draftului și legătura lui cu issue-ul. |

## Ordinea pe care o recomand

1. **Conversație live, apoi fluiditate.** Pe un profil aprobat, verifică o discuție în română: „Vreau rating cu jumătăți de stea”, „Aleg intervalul 1–5”, „Ce variantă am ales și ce rămâne de decis?”. Același composer funcționează pentru întrebări, clarificări și schimbări de direcție. O eroare de autentificare sau un timeout trebuie să păstreze textul și să indice problema. Apoi verifică streamingul pe modelul ales și adaugă **Stop** pentru o cerere în curs. Măsoară timpul până la primul răspuns pe acest scenariu.
2. **Prima citire MCP utilă chiar în răspuns.** Începe cu un issue dintr-un repo de test sau un frame Figma salvat. La „Verifică și designul”, modelul cere o capabilitate de citire permisă; serverul verifică proiectul, referința, autorizarea și limitele. Răspunsul arată un link către sursă, revizia când există și ce a rămas neverificat. Dacă există mai multe frame-uri potrivite, chatul cere alegerea unuia. Dacă accesul lipsește sau rezultatul e parțial, îl etichetează. Citește apoi un fișier dintr-un repo autorizat la un commit identificabil. Baza țintă de dezvoltare poate urma cu o conexiune read-only separată de PostgreSQL-ul intern Prism: mai întâi schema, apoi câteva citiri aprobate și limitate, fără SQL arbitrar de la model. Rezultatele furnizorilor sunt date de referință; ce poate fi trimis modelului se stabilește în configurarea proiectului.
3. **Un singur flux issue → cod → draft PR, demonstrat cap-coadă.** Alege un tracker și un repo de test autorizate. Arată propunerea și ținta exactă, cere aprobarea și recitește issue-ul creat; păstrează ID-ul și linkul. Pentru o schimbare de produs, rulează implementarea într-un mediu izolat, cu verificări independente pe commitul rezultat. Arată diff-ul și verificările, apoi cere o aprobare separată înainte de push și draft PR. Recitește draftul și afișează legătura cu issue-ul. Dacă issue-ul s-a creat dar publicarea PR-ului a eșuat, păstrează issue-ul și arată blocajul. Un timeout la scriere cere reconciliere înainte de retry.

## Ce ar face aplicația mai fluidă

| Prioritate | Idee | Cum ar arăta în aplicație |
|---|---|---|
| P0 | **Configurare per proiect, într-un singur loc** | Trei zone scurte: **Model de conversație**, **Agent de cod**, **Surse**. Pentru fiecare: „neconfigurat”, „configurat”, „verificat” sau „necesită reconectare”, cu pasul concret de remediere. Cheile și permisiunile rămân separate. |
| P0 | **Un composer, cu surse atașabile** | **Send** pentru conversație, un buton de atașare pentru issue/frame/fișier și o acțiune secundară pentru draft. Arată imediat mesajul și starea reală: „Se citește frame-ul” sau „Se așteaptă răspunsul modelului”. |
| P0 | **Dovezi lângă răspuns** | Afișează referințele ca elemente compacte: `Issue #42`, `Figma · Rating`, `ratings.ts @ <SHA>`. Un click deschide detaliul. Separă ce a fost observat, ce e o ipoteză și ce sursă lipsește. Panoul lateral păstrează detaliile fără să îngroape conversația. |
| P1 | **Memorie controlabilă** | Titluri utile pentru sesiuni, căutare în istoric și opțiune de a fixa o decizie. Pentru fire lungi, testează un rezumat compact, editabil; arată când răspunsul folosește rezumatul și când o parte din istoric a ieșit din context. |
| P1 | **O singură pagină de livrare pentru un task** | Într-o cronologie: cerință → issue → commit → verificări → draft PR. Arată linkuri reale, diferențele și pasul de reluat. Separă stările „așteaptă aprobarea”, „eșuat” și „rezultat extern necunoscut”. |

Pentru prima demonstrație, aș amâna suportul pentru mai mulți trackeri în același flux, sincronizarea bidirecțională generală, multi-agent și merge automat. Scenariul de mai sus validează valoarea produsului cu o singură schimbare de la conversație până la draft PR.

**Referințe:** [configurarea și verificările curente](local-ai-settings.md), [contractul de chat și aprobări](dev-prism-ai-specs/09_CHAT_AND_ACTIONS.md), [roadmap G5–G7](dev-prism-ai-specs/14_IMPLEMENTATION_ROADMAP.md). Ordinea pentru experiența de produs nu înlocuiește verificările live Azure DevOps și Figma pentru Local MVP.
