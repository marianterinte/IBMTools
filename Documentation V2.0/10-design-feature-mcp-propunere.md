# Design feature cu sau fără design vizual

**Stare:** pilotul Penpot este implementat în cod. LED-ul verde din Connectivity confirmă conectarea pentru citire, nu permisiunea de a scrie într-un fișier. Scrierea folosește o sesiune MCP separată.

## Flux

1. **Describe the feature.** Scrii rezultatul dorit în limbaj natural, ca în **New feature**. Prism poate propune titlu, comportament și criterii editabile. De exemplu: „Refă lista de preparate pe homepage. Păstrează Add și Delete și fă lista ușor de folosit pe mobil.” Este o propunere de produs, nu o comandă de implementare.
2. **Alegi dacă vrei design vizual.** `Without visual design` păstrează brief-ul. `Create design in Penpot with AI` trimite specificația revizuită la IBM și arată o schiță în Prism. Rămâne disponibil `Attach existing design` pentru legături Penpot și Figma.
3. **Verifici și aprobi crearea.** Dai linkul fișierului și selectezi pagina/sesiunea dacă providerul cere asta. Prism arată pe scurt ce va adăuga și în ce fișier. Pentru prima probă, creează un frame nou într-un fișier demo ales, fără să suprascrie sau să importe capturi în alte pagini. După scriere, Prism recitește obiectul și arată linkul frame-ului confirmat. Dacă providerul nu poate confirma rezultatul, păstrează draftul și cere verificarea destinației înainte de retry.
4. **Save designed feature.** Butonul salvează recordul în Prism cu sau fără design; dacă designul a fost generat, salvează identitatea și linkul rezultatului verificat. `Publish to GitHub board`, debifat implicit, deschide același review de issue/board existent după salvare. Dacă publicarea eșuează, feature-ul rămâne salvat și rezultatul extern se afișează separat.
5. **Implement in code.** Acțiune ulterioară, cu aprobarea ei, pe același feature. Codul pornește de la brief și, când există și accesul este verificat, de la contextul frame-ului pe care l-ai revizuit. În review se vede ce parte din design a fost folosită; un link atașat singur nu înseamnă că modelul l-a citit.

## Provideri și proba necesară

- **Penpot:** [MCP-ul oficial](https://help.penpot.app/mcp/) lucrează în tabul conectat. PAT-ul din Prism rămâne pentru citiri API. Adaptorul Prism verifică fișierul și pagina, apoi adaugă un singur frame prin operații fixe; modelul produce exclusiv date de layout (texte și dreptunghiuri, maximum 28 de straturi). După scriere, Prism recitește frame-ul. Pentru implementarea cu design, redeschide pagina și conectează pluginul; review-ul afișează o copie a layout-ului citit și revizia, dacă este disponibilă. În acest pilot se pot folosi astfel frame-urile confirmate de Prism. O simplă legătură rămâne referință.
- **Figma:** [Write to canvas](https://developers.figma.com/docs/figma-mcp-server/write-to-canvas/) cere un plan eligibil, client compatibil și drept de editare pe fișier. Este un flux diferit de capturarea unei pagini web. Până la o probă separată cu contul și clientul Prism, Figma rămâne opțiune de referință/citire. Un link, un PAT sau starea verde nu demonstrează write.

## Pornire și probă

1. Pornește [demo-ul local](08-demo-local.md). Într-un terminal separat, rulează `./infra/penpot-mcp-local.ps1` și lasă procesul deschis. Scriptul pregătește `@penpot/mcp@2.20.0`; MCP și pluginul ascultă doar pe loopback, fără unelte de acces la fișierele gazdei. Pornește acest serviciu doar când ai nevoie să lucrezi cu designul.
2. Într-un fișier sintetic din Penpot, alege **Plugins → Load from URL**, introdu `http://localhost:4400/manifest.json`, pornește pluginul și conectează-l. Copiază ID-ul sesiunii și adresa completă din editor (cu fișier, pagină și echipă). Folosește rolul Manager în Prism pentru acces la MCP local.
3. După **Approve and create in Penpot**, verifică linkul rezultat. Într-o probă negativă, conectează o altă pagină și confirmă că fișierul nu este modificat. Dacă răspunsul se pierde, folosește **Retry / check Penpot frame** din același review; operația este regăsită după markerul ei, fără o nouă scriere. Un reload în același tab recuperează review-ul; ID-ul sesiunii se reintroduce.

**Verificare:** build .NET Release, lint/build React, probe de validare și un fixture al canvasului pentru țintă greșită, creare, recitire de frame redenumit și citirea unui text modificat. Serverul oficial a răspuns pe loopback și a refuzat sesiunea neconectată. Pe o copie Prism la `5083` și PostgreSQL izolat au trecut: `401` fără sesiune, `403` ca Developer, `400` fără acord IBM sau aprobare pentru canvas, salvare și replay ale brief-ului, `404` pentru un design necunoscut și compatibilitatea endpointului de implementare cu POST fără body și POST JSON. Instanța partajată nu a fost repornită. Crearea efectivă într-un fișier Penpot și rularea IBM completă necesită o sesiune de editor autorizată; nu sunt declarate verificate.

## Code review

- **Compatibilitate:** endpointul de implementare acceptă în continuare POST fără body. Proba izolată a prins și confirmat remedierea unei regresii de rutare (`404` în locul conflictului de configurare).
- **Reluare și date private:** reîncercarea verifică operația salvată, găsește frame-ul după marker inclusiv după redenumire și nu creează un duplicat. Salvarea repetată a unui frame confirmat indică același feature. Recuperarea în același tab păstrează doar adresa canonică și review-ul, fără ID-ul sesiunii pluginului sau parametri de partajare.
- **Limitare rămasă:** potrivirea aspectului final cu designul este evaluată de om. Parserul canvasului acoperă texte și dreptunghiuri cu umplere solidă; grupuri, imagini, gradienți și structuri mai complexe nu fac parte din proba acestui pilot.
