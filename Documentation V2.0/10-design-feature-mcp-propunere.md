# Design feature cu sau fără design vizual

**Stare:** Design feature citește și scrie pe canvas prin Penpot MCP local. Indicatorul verde **Connected** confirmă contul API (PAT); **Verifică pluginul MCP** din Connectivity și **Check Penpot destination** din formular verifică separat sesiunea editorului. Nici indicatorul de cont, nici detectarea paginii nu confirmă dreptul de editare: Penpot îl verifică la scriere.

## Flux

1. **Describe the feature.** Scrii rezultatul dorit în limbaj natural, ca în **New feature**. Prism poate propune titlu, comportament și criterii editabile. De exemplu: „Refă lista de preparate pe homepage. Păstrează Add și Delete și fă lista ușor de folosit pe mobil.” Este o propunere de produs, nu o comandă de implementare.
2. **Alegi dacă vrei design vizual.** **Without visual design** păstrează brief-ul. Ca Manager, alege **Create design in Penpot with AI**, apoi **Generate visual draft with IBM** pentru a trimite specificația și a vedea schița. Completează întâi **Feature name** și **Specification**, manual sau prin **Generate specification with AI**; criteriile singure nu deblochează butonul. Generarea schiței nu cere un editor conectat. **Attach existing design** rămâne disponibil pentru referințe Penpot și Figma.
3. **Verifici destinația.** Prism detectează automat pagina din singurul tab conectat prin MCP, inclusiv când revii în Prism după conectare. Afișează numele fișierului și al paginii și URL-ul sub **Exact destination link**. Nu trebuie să copiezi un link de fișier sau un ID de sesiune. Dacă nu există o destinație verificată, Prism arată pașii de configurare și nu permite scrierea.
4. **Create in Penpot and save feature.** Cât timp schița este **Draft only · not saved in Penpot**, nu există un frame sau un link rezultat. După aprobare, Prism creează un frame editabil, îl recitește și salvează automat feature-ul cu linkul confirmat. Dacă frame-ul a fost confirmat, dar salvarea feature-ului eșuează, **Save designed feature** reia atașarea fără a crea alt frame. Același buton salvează un brief fără scriere pe canvas. **Publish to GitHub board**, debifat implicit, deschide review-ul de issue și board după salvare.
5. **Implement feature.** Mai târziu, de pe același feature, poți folosi doar brief-ul sau bifa **Use the reviewed Penpot design in code**. Opțiunea cere un frame creat și confirmat prin MCP și pagina lui conectată. Prism recitește frame-ul și afișează în review layout-ul folosit, momentul citirii și revizia, când este disponibilă. Layout-ul se trimite la IBM la implementarea aprobată.

**Revizuiești designul:** **View full screen** arată schița înainte de creare sau snapshotul salvat din tabul **Design**. **Open frame in Penpot** deschide frame-ul exact și include editările ulterioare din editor. Pentru un brief care nu a fost publicat și a cărui implementare nu a început, **Recreate design** redeschide specificația. Editează textul, generează o altă schiță și aprobă separat crearea; Prism atașează noul frame la același feature, iar cel anterior rămâne în Penpot.

## Provideri și proba necesară

- **Penpot:** [MCP-ul oficial](https://help.penpot.app/mcp/) lucrează în sesiunea autentificată din editor; PAT-ul poate confirma echipa dacă pluginul nu furnizează ID-ul ei. Scrierea adaugă un frame și straturile lui; modelul furnizează doar date de layout validate (texte și dreptunghiuri, maximum 28 de straturi). Nu există fallback de scriere prin API. Un link atașat manual sau rămas din pilotul API poate fi deschis ca referință, dar nu activează folosirea frame-ului la implementare.
- **Figma:** [Write to canvas](https://developers.figma.com/docs/figma-mcp-server/write-to-canvas/) cere un plan eligibil, client compatibil și drept de editare pe fișier. Din tabul **Design** al unui feature salvat, Prism verifică dacă profilul Remote MCP oferă `use_figma`, apoi verifică pagina din link (prima pagină pentru un link fără selecție). Un PAT REST sau Desktop MCP nu este suficient pentru scriere.

## Generează sau regenerează dintr-un feature salvat

Deschide **Design → Visual design** pe feature. Prism folosește descrierea salvată și criteriile de acceptare disponibile, plus notele opționale. Alege **Penpot MCP** sau **Figma Remote MCP**, verifică destinația și generează o schiță. **Review frame creation** afișează schița și linkul destinației înainte de confirmare. După succes ai un link direct la noul frame editabil; cadrele anterioare rămân în editor. Noua variantă se salvează separat de planurile și rezultatele de livrare deja aprobate. Dacă scrierea nu a fost confirmată, **Review or recheck frame** reia verificarea aceleiași operații, fără a crea un duplicat. Mockup-ul folosește straturi editabile de text și dreptunghiuri.

**Verificare:** în Chrome, cu răspunsuri simulate pentru generare și scriere, a trecut fluxul pentru ambii provideri, inclusiv confirmarea explicită, reluarea aceleiași operații după reîncărcare și regenerarea într-un alt editor. API-ul real a respins o revizie veche și accesul Developer la scriere. Verificarea Penpot a raportat `PluginNotConnected`; scrierea noului flux în editoare nu a fost executată live.

**După refactorul `c8ad3f7`:** proba Chrome a verificat din nou, cu răspunsuri simulate, destinația exactă din dialog, retrimiterea aceleiași operații după un răspuns neconfirmat și reîncărcare, linkul rezultat, preview-ul pe tot ecranul și disponibilitatea butonului **Regenerate design**. Proba nu confirmă scrierea live în Figma sau Penpot prin rutele pentru feature-uri existente.

## Pornire și probă MCP

1. Pornește [demo-ul local](08-demo-local.md). Într-un terminal separat, rulează `./infra/penpot-mcp-local.ps1` și lasă procesul deschis. Scriptul pregătește `@penpot/mcp@2.20.0`; MCP și pluginul ascultă doar pe loopback, fără unelte de acces la fișierele gazdei. Pornește acest serviciu doar când ai nevoie să lucrezi cu designul.
2. În fișierul din editor, alege **Plugins (Ctrl+Alt+P)**. La prima configurare, introdu `http://localhost:4400/manifest.json` în **Write a plugin URL**, apoi alege **Install → Allow**. La **Penpot MCP Plugin**, alege **Open → Connect MCP Server**. Folosește rolul Manager în Prism. **Create design in Penpot with AI** afișează destinația detectată; **Check Penpot destination** o verifică din nou la cerere.
3. După **Create in Penpot and save feature**, găsești linkul frame-ului în tabul **Design** al feature-ului. Dacă răspunsul Penpot se pierde, **Retry / check Penpot frame** caută markerul operației pe pagina aprobată. Un reload în același tab recuperează review-ul și adresa destinației după ce crearea a fost trimisă.

**Dacă nu apare destinația:** un manifest care răspunde confirmă serverul pluginului; `PluginNotConnected` înseamnă că trebuie să conectezi editorul, iar `MultipleSessions` că trebuie să lași doar tabul țintă. Dacă schimbi fișierul sau pagina după review, Prism refuză scrierea până verifici noua destinație. Un PAT valid nu trebuie regenerat doar pentru a reconecta editorul.

**Verificare live:** într-un fișier Penpot temporar, într-un profil separat de browser, adaptorul Prism a detectat pagina din pluginul oficial, a creat un frame editabil dintr-un layout sintetic și l-a recitit prin MCP. După reîncărcarea editorului, API-ul Penpot a confirmat prezența frame-ului și a textului. Testul nu a apelat IBM și nu a publicat un issue.

**Verificare live a legăturii:** o instanță Prism cu PostgreSQL izolat a detectat pagina prin MCP, a respins o pagină diferită și scrierea ca Developer, apoi a creat și recitit frame-ul prin MCP. La reîncercare a returnat același frame și același feature. Endpointul feature-ului a returnat linkul exact către frame. Fără plugin conectat, verificarea a raportat `PluginNotConnected`. În Chrome, cu un răspuns IBM sintetic, acțiunea din formular a trecut de la **Draft only** la feature-ul salvat, cu linkul către frame în tabul **Design**.

**Verificări locale și fixture:** build .NET Release, lint/build React, validare de layout, țintă greșită, recitire de frame redenumit și text modificat. Serverul oficial a refuzat sesiunea neconectată. Pe copia Prism la `5083` și PostgreSQL izolat au trecut: `401` fără sesiune, `403` ca Developer, `400` fără acord IBM sau aprobare pentru canvas, salvare și replay ale brief-ului, `404` pentru design necunoscut și POST de implementare cu și fără corp JSON. Generarea IBM și publicarea GitHub nu fac parte din proba live a canvasului.

**Verificare a recreării, cu fixture în Chrome:** modalul ocupă fereastra, iar linkul indică frame-ul exact. Formularul preia specificația existentă; după editare, generarea rămâne o schiță până la aprobare, iar salvarea revine la același feature. Proba a simulat răspunsurile de generare și de canvas; nu a scris în Penpot.

## Code review

- **Compatibilitate:** endpointul de implementare acceptă în continuare POST fără body. Proba izolată a prins și confirmat remedierea unei regresii de rutare (`404` în locul conflictului de configurare).
- **Reluare și date private:** reîncercarea verifică operația salvată, găsește frame-ul după marker inclusiv după redenumire și nu creează un duplicat. Salvarea repetată a unui frame confirmat indică același feature. Recuperarea în același tab păstrează doar adresa canonică și review-ul, fără ID-ul sesiunii pluginului sau parametri de partajare.
- **Limitare rămasă:** potrivirea aspectului final cu designul este evaluată de om. Parserul canvasului acoperă texte și dreptunghiuri cu umplere solidă; grupuri, imagini, gradienți și structuri mai complexe nu fac parte din proba acestui pilot.
