# AI Design and Justification

## 1. Muc dich

TicTacToang su dung AI theo bon vai tro tach biet:

1. **AI doi thu**: tao nuoc di cho che do Easy va Hard.
2. **AI phan tich nuoc di**: de xuat nuoc di tot nhat va giai thich tai sao.
3. **AI ho tro quan tri**: du bao doanh thu membership va dien giai so lieu.
4. **He thong phat hien fair-play**: flag tran dau/nguoi choi can xem xet dua tren thong ke, khong tu dong xu phat.

Thiet ke nay co chu y tach *quyet dinh nghiep vu co the kiem chung* khoi *phan dien giai ngon ngu*. Nguoi dung va giang vien co the kiem tra ket qua thuat toan ngay ca khi khong cau hinh OpenAI API key.

---

## 2. Kien truc va luong du lieu

### 2.1 Cac thanh phan

| Thanh phan | Vai tro |
| --- | --- |
| `GomokuAi` | Chon nuoc di cho bot Easy/Hard. |
| `MoveAnalysisService` | Tinh diem cac nuoc di hop le, chon top 3 va luu audit. |
| `IMoveAnalysisNarrator` / `OpenAiMoveNarrator` | Dien giai bang tieng Viet tu evidence da tinh san. |
| `MembershipRevenueService` | Tong hop transaction membership va du bao doanh thu thang ke tiep. |
| `FairPlayScannerService` | Tinh risk score tu ty le thang va thoi gian trung binh moi nuoc. |
| `IManagementInsightNarrator` / `OpenAiManagementNarrator` | Tao tom tat quan tri bang tieng Viet cho revenue/fair-play. |
| `AiAnalysisAudit` | Luu vet viec yeu cau phan tich nuoc di: tran, nguoi yeu cau, so nuoc, board hash, provider, model va nuoc duoc de xuat. |

### 2.2 Nguyen tac luong xu ly

```text
Match / MembershipTransaction / Move timing
              |
              v
  Deterministic service (rule, heuristic, forecast)
              |
              +--> Ket qua co the kiem chung, duoc dung lam su that nghiep vu
              |
              v
 Optional OpenAI narrator (chi nhan evidence da tinh)
              |
              +--> JSON co schema co dinh: title/summary/advice
              |
              v
 UI Game hoac Admin Dashboard
```

Neu `OpenAI:ApiKey` khong duoc cau hinh, API loi, timeout, hoac JSON khong hop le, he thong **khong bi dung**. No dung explanation deterministic mac dinh va hien provider la `Heuristic engine` hoac `Deterministic forecast`.

---

## 3. AI doi thu Gomoku

### 3.1 Easy AI

Easy AI chon ngau nhien mot o trong cac o ke can nuoc di truoc do. Neu khong co o ke can, no chon ngau nhien mot o trong cac o trong.

**Justification:**
- Tao trai nghiem de cho nguoi moi.
- Chi phi tinh toan O(n) tren danh sach o trong, khong can search tree.
- Cach choi khong hoan hao mot cach co chu dich, tao do kho phan biet ro voi Hard AI.

### 3.2 Hard AI: Minimax co Alpha-Beta Pruning

Hard AI cho tran 2 nguoi dung **depth-limited Minimax** voi **alpha-beta pruning**.

1. Tao candidate moves tu cac o trong gan quan co (ban kinh 2 o). Nuoc dau tien la o trung tam ban co.
2. Cham diem candidate dua tren kha nang tao line cua bot va line cua doi thu.
3. Giu toi da 10 candidate co diem cao nhat.
4. Thu nuoc cua bot, sau do gia lap phan hoi cua doi thu voi depth = 2.
5. Alpha-beta cat nhanh cac nhanh khong the cai thien ket qua hien tai.
6. Chon nuoc co utility lon nhat.

Ham danh gia quet 4 huong: ngang, doc, cheo xuong va cheo len. Cua so 5 o su dung trong so:

| So quan trong mot line khong bi chan | Trong so |
| --- | ---: |
| 1 | 2 |
| 2 | 20 |
| 3 | 250 |
| 4 | 4,000 |
| 5 | 10,000,000 |

Gia tri ban co = `score(bot) - score(opponent)`. Thang ngay lap tuc duoc uu tien voi `WinScore`.

**Justification:**
- Gomoku co branching factor rat lon tren board 10x10 va 15x15; Minimax day du la khong kha thi trong web request.
- Depth 2 va candidate limit 10 giu phan hoi nhanh, dong thoi van thay duoc "toi di - doi thu dap tra".
- Alpha-beta pruning giam so node can danh gia ma khong doi ket qua Minimax trong cung thu tu duyet.
- Candidate gan quan co giam o vo nghia, phu hop tinh chat cua Gomoku: nuoc manh thuong nam gan cac quan da danh.
- Che do 3 nguoi su dung heuristic win/block/score thay vi Minimax 2 phe, vi Minimax co gia dinh zero-sum hai doi thu khong con dung cho 3 marker.

**Gioi han can trinh bay trung thuc:** Hard AI la AI game mang tinh heuristic, khong phai model machine learning va khong dam bao nuoc di toi uu toan cuc tren board lon.

---

## 4. AI phan tich nuoc di

### 4.1 Dieu kien su dung

`MoveAnalysisService` chi cho phep:
- Nguoi yeu cau la thanh vien cua tran.
- Tran dang `Active`.
- Den luot nguoi choi do (hoac den luot AI trong tran co AI).

Dieu nay tranh phan tich trang thai khong hop le va tranh nguoi ngoai xem thong tin tran.

### 4.2 Thuat toan cham diem

Voi moi o trong, he thong gia lap dat marker hien tai va tinh line tot nhat theo 4 huong. Moi line lay:
- `LongestLine`: do dai line lien tiep.
- `OpenEnds`: so dau line chua bi chan.
- `LineScore = 10^min(line, 5) + OpenEnds * 75`.

He thong cung tinh diem phong thu cao nhat cua cac doi thu. Tong diem candidate:

```text
score = immediateWin * 1,000,000
      + immediateBlock * 500,000
      + offenseScore
      + defenseScore * 0.9
```

Sau do sap xep theo thu tu:
1. Thang ngay.
2. Chan thang ngay cua doi thu.
3. Tong score.
4. Gan tam ban co.

Ket qua tra ve 1 nuoc khuyen nghi va toi da 2 phuong an thay the, cung ly do va muc do co hoi/rui ro. UI danh dau o khuyen nghi tren board, nhung **khong tu dong danh nuoc**.

### 4.3 Audit va tinh truy vet

Moi lan phan tich tao `AiAnalysisAudit`, luu:
- Match ID va player yeu cau.
- Move number tai thoi diem phan tich.
- `BoardHash`: 16 ky tu dau cua SHA-256 tren danh sach nuoc di.
- Provider/model da dung.
- O duoc khuyen nghi va thoi diem tao.

**Justification:** audit cho phep doi chieu ket qua AI voi trang thai ban co cu the, phuc vu demo quan tri va truy vet khi co tranh chap.

### 4.4 Vai tro cua OpenAI

OpenAI **khong chon toa do, khong tinh diem, khong thuc hien nuoc di**. Neu co API key, `OpenAiMoveNarrator` chi nhan evidence gom top candidates va deterministic summary, sau do viet `title`, `explanation`, `advice` bang tieng Viet.

Request dung Responses API, JSON Schema strict, va system instruction cam tuong tuong toa do/score/luat. Khi OpenAI khong kha dung, deterministic explanation van duoc tra ve.

**Justification:**
- Logic game khong bi phu thuoc vao output xac suat cua LLM.
- LLM phu hop nhat voi nhiem vu dien giai ngon ngu tu nhien cho nguoi dung.
- JSON Schema giam loi parse va han che output khong dung format.

---

## 5. Phat hien tran dau dang nghi (fair-play)

### 5.1 Du lieu va pham vi

Scanner chi doc tran `Completed` co **toan nguoi choi**, khong tinh tran chua ket thuc va khong tinh bot match. Moi player can it nhat 3 tran hoan thanh de duoc danh gia.

Chi so dau vao:
- So tran hoan thanh.
- So tran thang va win rate.
- `AverageSecondsPerMove`: trung binh `TimeTakenSeconds` tren cac nuoc cua player.

### 5.2 Rule-based risk score

| Dieu kien | Risk score | Ly do |
| --- | ---: | --- |
| Win rate >= 80% va trung binh <= 5 giay/nuoc | 75 | Thang cao ket hop toc do bat thuong. |
| Win rate >= 70% va trung binh <= 8 giay/nuoc | 50 | Thang tren trung binh va danh nhanh. |
| Win rate >= 90% | 35 | Ty le thang rat cao, can review. |

Scanner chi tao flag khi score > 0, sap xep giam dan theo risk score roi win rate. UI Admin hien score, ly do, thong ke va trang thai `Review required`.

### 5.3 Quy tac an toan

Feature nay **khong co ban hammer**, khong khoa account, khong doi role va khong tu dong sanction. Narrative cua OpenAI duoc rang buoc la "review signal, never a verdict" va "never recommend automatic bans".

**Justification:**
- Chi so thong ke chi la tin hieu, khong phai bang chung gian lan. Nguoi choi gioi, danh nhanh, hoac co sample nho co the bi false positive.
- Human-in-the-loop phu hop voi fairness, giam rui ro xu phat sai va tao du lieu cho nguoi van hanh xem replay/ngu canh account truoc khi quyet dinh.
- Rule-based scoring de giai thich: admin biet chinh xac tai sao flag xuat hien.

---

## 6. Du bao doanh thu membership

### 6.1 Du lieu

`MembershipRevenueService` doc `MembershipTransaction` co trang thai `Succeeded` hoac `Refunded`, tong hop 6 thang gan nhat:
- Payments.
- Refunds.
- Net revenue = payments - refunds.
- So premium members thanh toan phan biet theo player.

### 6.2 Forecast deterministic

Du bao thang tiep theo dung 3 thang gan nhat (hoac it hon neu chua du data):

```text
weightedAverage = sum(netRevenue[i] * weight[i]) / sum(weight[i])
trend = (newest - oldest) / (count - 1)
prediction = max(0, round(weightedAverage + trend * 0.35, 2))
```

Trong so tang dan theo thoi gian, vi du cho 3 thang la 1, 2, 3; thang moi gan nhat co anh huong lon hon.

**Justification:**
- Du lieu membership cua capstone la nho; mo hinh ML phuc tap se overfit va khong co gia tri khoa hoc hon.
- Weighted moving average + trend de giai thich, on dinh, chi phi tinh toan thap, phu hop dashboard quan tri.
- `max(0, ...)` tranh du bao doanh thu am, khong co y nghia trong bai toan nay.

### 6.3 Trang thai demo va production

Hien tai membership transaction trong demo la **payment simulation/mock data**. Seed tao transaction de dashboard khong trong. Chua co PayPal/Stripe checkout da xac minh hay webhook production.

De dung voi doanh thu that can:
1. Tao checkout session o payment provider.
2. Luu transaction tam o trang thai pending.
3. Xac minh webhook co signature hop le.
4. Chi chuyen sang `Succeeded`, cap premium va dua vao forecast sau khi payment duoc xac nhan.
5. Xu ly refund/chargeback thanh transaction refund rieng.

OpenAI, neu duoc cau hinh, chi viet nhan xet tieng Viet tren evidence doanh thu; no khong tu tinh lai forecast.

---

## 7. Cau hinh OpenAI va fallback

Khong commit API key vao source code. Cau hinh qua environment variables:

```powershell
$env:OpenAI__ApiKey = "your_api_key"
$env:OpenAI__Model = "gpt-4o-mini"
dotnet run --project src\TicTacToang.Web
```

Neu khong co `OpenAI__ApiKey`, he thong van hoat dong day du voi:
- Hard bot Minimax.
- Move analyzer heuristic.
- Revenue forecast weighted/trend.
- Fair-play rule score.
- Narrative deterministic mac dinh.

HTTP client co timeout 12 giay. Loi HTTP, timeout va JSON parsing deu duoc catch, log warning va fallback ve ket qua deterministic; khong lam hong luong game/admin.

---

## 8. Demo data va cach kiem thu

Khi `Seed__DemoData=true`, data seed gom user, membership transaction, fair-play sample, rooms va social data. He thong co generator phuc vu analytics:
- Tao cac tran human draw-safe cho den it nhat 10,000 nuoc di.
- Duy tri 10 tran AI Hard vs AI Hard da hoan thanh.

Chay seed thu cong:

```powershell
dotnet run --project src\TicTacToang.Web -- --seed-analytics
```

De tao sample business volume cho dashboard, chay them:

```powershell
dotnet run --project src\TicTacToang.Web -- --seed-business-data
```

Lenh nay tao 5,000 account tong hop. Chinh xac 2,575 account (51.5%) co Premium active va payment history hang thang. Moi account Premium duoc gan thoi gian tham gia ngau nhien 1-5 thang; payment dau tien luon som hon hoac bang so thang do tinh tu hien tai, sau do co renewal theo thang den hien tai. Lenh idempotent nen chay lai khong tao ban ghi trung.

Kiem thu da co trong `tests/TicTacToang.Domain.Specs`:
- Hard Minimax chon nuoc thang ngay.
- Luat 5 quan lien tiep, diagonal win, occupied-cell, turn order.
- 3-player turn rotation.
- Draw-safe board khong tao five-in-a-row.
- Room settings va history privacy.

---

## 9. Gioi han va huong phat trien

1. Heuristic move analysis khong phan tich cay Minimax day du nhu Hard bot; no uu tien toc do UI va kha nang giai thich.
2. Fair-play score chua dung phan phoi thong ke, device fingerprint, IP, hay anti-cheat telemetry; no la he thong screening ban dau.
3. Forecast la baseline cho 3 thang, chua co seasonality, cohort retention, churn model hay prediction interval.
4. OpenAI output duoc gioi han la narrative, nhung van can monitoring chi phi, rate limit va privacy policy neu dua vao production.
5. Doanh thu hien la demo; can payment webhook that de ket qua tai chinh co gia tri van hanh.

Huong phat trien hop ly la thu thap du lieu da an danh va du thong ke, danh gia precision/false-positive cua fair-play flag, sau do moi can nhac supervised anomaly detection. Bat ky model tu dong nao cung chi nen **xep hang rui ro**, con quyet dinh xu phat phai do nguoi van hanh thuc hien.

---

## 10. Tom tat de bao ve

> He thong ap dung AI theo mo hinh hybrid. Cac quyet dinh can dung va kiem chung, nhu nuoc di bot, xep hang nuoc di, risk score va revenue forecast, deu duoc tinh bang thuat toan deterministic trong backend. OpenAI chi dung de dien giai evidence thanh ngon ngu tieng Viet co schema rang buoc. Cach tach nay giu luat game va du lieu quan tri on dinh, co fallback khi AI service loi, de audit, va tranh de LLM tu dong ra quyet dinh nhay cam nhu khoa tai khoan hay xu phat nguoi choi.
