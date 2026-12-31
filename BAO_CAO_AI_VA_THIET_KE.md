# Báo cáo tích hợp AI và thiết kế hệ thống TicTacToang

## 1. Tổng quan đề tài

TicTacToang là ứng dụng web chơi cờ Gomoku được kết hợp các chức năng quản lý người chơi, phòng chơi, lịch sử trận, membership và phân tích vận hành. Dự án mở rộng bài toán board game thành một hệ thống có dữ liệu kinh doanh và hỗ trợ người vận hành ra quyết định.

Mục tiêu tích hợp AI là hỗ trợ phân tích nước đi, giải thích các chỉ số vận hành và chuyển câu hỏi ngôn ngữ tự nhiên thành kế hoạch phân tích có cấu trúc. Hệ thống được thiết kế để **quyền truy cập, phép tính và hành động quan trọng vẫn do mã phía server quyết định**, không giao trực tiếp cho mô hình ngôn ngữ.

> Báo cáo mô tả mã nguồn tại commit `fb03a21` và trạng thái triển khai demo AWS được ghi nhận trong quá trình thực hiện. Dữ liệu seed và cấu hình LLM có thể khác nhau giữa local và môi trường triển khai.

## 2. Kiến trúc tổng quan

Hệ thống sử dụng ASP.NET Core, Blazor và các lớp được phân chia theo hướng Clean Architecture:

| Lớp | Trách nhiệm chính |
|---|---|
| Web / API | Giao diện Blazor, endpoint HTTP, nhận yêu cầu và hiển thị kết quả. |
| Application | Điều phối use case, kiểm tra quyền/ngữ cảnh, gọi thuật toán, cache, giao diện trừu tượng cho AI và lưu trữ. |
| Domain | Các khái niệm và quy tắc nghiệp vụ như người chơi, trận đấu, phòng và membership. |
| Infrastructure | EF Core, SQLite/PostgreSQL, kết nối Ollama/OpenAI và hiện thực các abstraction. |

Các `IAnalyticsPlanInterpreter`, `IAnalyticsPlanReviewer`, `IMoveAnalysisNarrator` và `IManagementInsightNarrator` là abstraction giữa application và nhà cung cấp mô hình. Điều này giúp thay thế provider mà không đặt lời gọi HTTP trực tiếp vào quy tắc trò chơi.

Đây là **kiến trúc phân lớp theo hướng Clean Architecture**, không nên khẳng định toàn bộ hệ thống đã là DDD đầy đủ, CQRS hoàn chỉnh hay microservices. Các use case vẫn dùng chung `IApplicationStore`; cần đánh giá thêm trước khi mô tả là hệ thống phân tán.

## 3. Các thành phần AI và phân tích

### 3.1. Bot chơi cờ

**Mục tiêu:** tạo đối thủ máy để người chơi có thể thử chiến thuật mà không cần người chơi khác.

**Cách vận hành:**

1. Server dựng lại bàn cờ từ lịch sử nước đi.
2. Bot dễ chọn ngẫu nhiên, ưu tiên các ô gần nước đi trước của đối thủ khi có thể.
3. Bot khó trong trận hai người dùng **Minimax với cắt tỉa Alpha-Beta**, kết hợp hàm đánh giá và giới hạn danh sách nước đi ứng viên.
4. Kết quả được chuyển về game flow để thực hiện nước đi theo luật server.

Bot khó hiện tìm kiếm với độ sâu 2 và tối đa 10 ứng viên ở mỗi bước. Với nhiều hơn một đối thủ, code chuyển sang lựa chọn heuristic thay vì Minimax hai người. Đây là **AI tìm kiếm theo luật**, không phải LLM hoặc mô hình tự học; không bảo đảm tìm được nước đi tối ưu toàn cục.

**Mã liên quan:** `src/TicTacToang.Application/Services/GomokuAi.cs`.

### 3.2. Phân tích nước đi

**Mục tiêu:** gợi ý nước đi và giải thích ngắn cho người chơi trong một trận đang diễn ra.

**Luồng xử lý:**

1. Kiểm tra tài khoản đang hoạt động, người yêu cầu là người tham gia và trận đang active; kiểm tra lượt theo điều kiện trong `MoveAnalysisService`.
2. Dựng bàn cờ và đánh giá các ô trống theo heuristic tấn công và phòng thủ, xét đường liên tiếp và đầu thoáng.
3. Ưu tiên nước thắng ngay, sau đó chặn đối thủ thắng ngay, rồi xét điểm và khoảng cách đến tâm.
4. Chọn tối đa ba ứng viên; gửi bằng chứng đã tính cho narrator nếu provider được cấu hình.
5. Nếu OpenAI không sẵn sàng, trả phần giải thích xác định sẵn. Kết quả chỉ là đề xuất, không tự đánh cờ.
6. Ghi audit phân tích gồm trận, người yêu cầu, số nước, board hash, provider và nước khuyến nghị.

Việc **chọn nước đi do heuristic C# thực hiện**; LLM tùy chọn chỉ diễn giải bằng chứng. Kết quả có thể sai hoặc bỏ sót chiến thuật dài, vì vậy không nên giới thiệu là lời giải tối ưu.

**Mã liên quan:** `MoveAnalysisService.cs`, `OpenAiMoveNarrator.cs`, `AiAnalysisAudits`.

### 3.3. Dự báo doanh thu membership

**Mục tiêu:** giúp người vận hành theo dõi thanh toán, hoàn tiền và có một ước lượng doanh thu tháng tới.

**Luồng xử lý:**

1. Thu thập giao dịch membership có trạng thái được chấp nhận trong sáu tháng gần nhất.
2. Tổng hợp từng tháng: thanh toán, hoàn tiền, doanh thu thuần và số người thanh toán phân biệt.
3. Tính dự báo bằng trung bình có trọng số của tối đa ba tháng gần nhất cộng `0,35 × xu hướng trung bình`; kết quả được chặn không âm.
4. Chuyển số liệu và dự báo cho OpenAI narrator nếu cấu hình hợp lệ; nếu không có, dùng phần tóm tắt định sẵn.
5. Hiển thị kết quả để người quản lý tham khảo.

**Giới hạn:** đây là dự báo heuristic, không phải mô hình machine learning được huấn luyện hoặc dự báo tài chính có bảo đảm. Chưa có đánh giá sai số ngoài mẫu; các biến như mùa vụ, churn, chi phí và chiến dịch chưa được mô hình hóa đầy đủ. Nếu nguồn giao dịch là seed/mock, forecast cũng dựa trên dữ liệu demo, không phải doanh thu thực.

**Mã liên quan:** `MembershipRevenueService.cs`, `OpenAiManagementNarrator.cs`.

### 3.4. Phát hiện tín hiệu fair-play

**Mục tiêu:** hỗ trợ người vận hành ưu tiên xem lại tài khoản có chỉ số bất thường, không tự động kết luận gian lận.

**Luồng xử lý:**

1. Chọn trận đã hoàn thành, không có người chơi AI.
2. Tổng hợp theo người chơi: số trận, số thắng, tỷ lệ thắng và thời gian trung bình mỗi nước.
3. Chỉ xét người chơi có ít nhất ba trận; áp dụng rule và điểm rủi ro.
4. Nếu có tín hiệu, tạo `FairPlayFlag` với lý do và trạng thái cần xem xét.
5. Narrator có thể giải thích cờ; nếu không có LLM, dùng thông báo xác định sẵn.
6. Người vận hành xem thêm replay và ngữ cảnh trước khi ra quyết định. Scanner **không tự ban** tài khoản.

Ví dụ rule hiện tại: tỷ lệ thắng từ 80% và thời gian trung bình không quá 5 giây tạo 75 điểm; từ 70% và không quá 8 giây tạo 50 điểm; hoặc tỷ lệ thắng từ 90% tạo 35 điểm khi không thỏa hai rule trước.

**Giới hạn:** ngưỡng trên là rule demo, chưa được hiệu chuẩn bằng dữ liệu gán nhãn, có thể tạo false positive/false negative. Thời gian nước đi thiếu hoặc không chính xác có thể làm sai kết quả. Đây không phải bộ phát hiện gian lận ML đã được xác thực.

**Mã liên quan:** `FairPlayScannerService.cs`, `OpenAiManagementNarrator.cs`.

### 3.5. Analytics Copilot

**Mục tiêu:** cho phép người có quyền hỏi bằng tiếng Việt hoặc tiếng Anh về doanh thu membership mà không tự viết SQL.

**KPI chat đang thực thi:** `gross_revenue`, `refund_amount`, `net_revenue`, trong cửa sổ năm tháng gần nhất. Không nên trình bày rằng chatbot đã trả lời tự do tất cả KPI trong dictionary, site activity hoặc mọi khoảng thời gian. Bộ lọc tháng trên dashboard là chức năng riêng.

**Luồng chính:**

```text
Câu hỏi từ người dùng
  → kiểm tra session hiện tại và role có KPI phù hợp
  → guard nội dung và phạm vi tenant
  → rate limit câu hỏi
  → tra cache theo role, scope và câu hỏi
  → AI Planner hoặc deterministic parser tạo structured plan
  → rule-based policy xét có cần AI Reviewer không
  → Reviewer tùy điều kiện: đồng ý hoặc yêu cầu làm rõ
  → server kiểm tra KPI và scope theo dictionary
  → service tổng hợp dữ liệu qua mẫu truy vấn C# cố định
  → trả câu trả lời, dữ liệu dashboard và loại chart
  → lưu cache và cố gắng ghi audit
```

**Structured plan** gồm intent, KPI, scope, time range, group by, chart và trạng thái cần làm rõ. LLM không có tool hoặc kết nối DB trong thiết kế prompt; server không thực thi SQL do LLM tạo. Các control an toàn quan trọng vẫn phải được xác thực bằng code và test, không dựa hoàn toàn vào prompt.

Nếu Admin hỏi mà không rõ phạm vi, Copilot có thể hỏi lại phạm vi tenant hay global. Với Analyst/Manager, quyền truy cập được giới hạn theo tenant; Global yêu cầu role được phép theo KPI dictionary.

**Lưu ý thực tế:** Mã nguồn đã cập nhật nhãn provider theo interpreter; cần kiểm tra nhãn của từng kết quả thực tế, vì hệ thống có thể dùng phương án dự phòng. Audit ghi tốt nhất có thể: lỗi ghi bị bắt và không chặn câu trả lời, vì vậy không bảo đảm mọi request đều có audit. Plan và nội dung giải thích có thể chứa văn bản do LLM tạo; cần cân nhắc lọc và thời hạn lưu trước production.

**Mã liên quan:** `AnalyticsConversationService.cs`, `AnalyticsCopilotQuestionGuard.cs`, `KpiDictionaryService.cs`, `AnalyticsCopilotService.cs`.

### 3.6. Reviewer AI có điều kiện

Reviewer là một bước kiểm tra bổ sung, không phải nhiều AI tranh luận liên tục.

1. Rule C# kiểm tra plan/câu hỏi có dấu hiệu cần review, ví dụ yêu cầu so sánh, forecast/trend hoặc shape plan không thuộc danh sách mong đợi. Từ “Arena” hoặc phạm vi Global đơn thuần không tự kích hoạt reviewer.
2. Nếu không cần review, không có lần gọi reviewer thứ hai.
3. Nếu cần review, provider Ollama hoặc OpenAI nhận câu hỏi và plan, trả `approved` cùng lý do.
4. Reviewer từ chối thì hệ thống yêu cầu làm rõ thay vì chạy dashboard ngay.
5. Nếu reviewer không khả dụng, hệ thống tiếp tục qua các kiểm tra server hiện có. Reviewer không được cấp quyền truy vấn hoặc thay đổi dữ liệu.

Đây là **workflow planner–reviewer có điều kiện**, chưa chứng minh reviewer độc lập thực sự về mô hình: hai bước có thể dùng cùng provider và cùng model. Cần evaluation để biết nó có cải thiện độ chính xác hay không. Mỗi lần gọi reviewer qua API phát sinh thêm token; với Ollama local, chi phí thể hiện ở tài nguyên máy và độ trễ. Không có số đo thực nghiệm để khẳng định tỷ lệ tiết kiệm cụ thể.

**Mã liên quan:** `AnalyticsPlanReviewPolicy.cs`, `OllamaAnalyticsPlanReviewer.cs`, `OpenAiAnalyticsPlanReviewer.cs`.

## 4. Model và provider

| Chức năng | Hiện thực đang có | Khi không khả dụng |
|---|---|---|
| Copilot planner và reviewer | Ollama `qwen3:1.7b` được cấu hình cho bản demo AWS; mã nguồn cũng hỗ trợ OpenAI theo cấu hình. | Planner dùng deterministic parser; reviewer bỏ qua và tiếp tục server validation. |
| Giải thích nước đi | OpenAI narrator tùy cấu hình. | Giải thích heuristic định sẵn. |
| Giải thích revenue/fair-play | OpenAI narrator tùy cấu hình. | Giải thích rule-based định sẵn. |
| Bot cờ | Minimax/heuristic C#, không gọi LLM. | Không phụ thuộc provider LLM. |

Ollama local không tính phí token API nhưng cần tài nguyên và mô hình phải được cài/chạy. OpenAI API có thể phát sinh chi phí riêng, không mặc định được bao gồm trong thuê bao ChatGPT. Cần kiểm tra cấu hình và bảng giá nhà cung cấp tại thời điểm triển khai; không đưa API key vào repository hoặc báo cáo.

## 5. Quản lý dữ liệu, dashboard và vận hành

### 5.1. Tenant, role và KPI dictionary

- Tài khoản có tenant/Arena; các role như Analyst, Manager và Admin có phạm vi xem khác nhau.
- `KpiDictionaryService` định nghĩa KPI và scope tối đa theo role. `AnalyticsCopilotService` kiểm tra lại actor hiện tại, session version, role và tenant trước khi lấy dashboard.
- Bộ guard kiểm tra câu hỏi trước lời gọi planner, trong đó có những mẫu yêu cầu thay đổi dữ liệu, truy vấn quá rộng, prompt injection và tenant không được phép. Bộ lọc từ khóa chỉ là một lớp phòng vệ, không bảo đảm nhận diện mọi cách diễn đạt.

### 5.2. Revenue dashboard và cache

Dashboard mặc định hiển thị năm tháng gần nhất. Người dùng có thể lọc từ tháng đến tháng trong phạm vi 12 tháng gần nhất; server từ chối khoảng không hợp lệ hoặc tháng tương lai. Biểu đồ theo thứ tự thời gian; bảng ledger có thể sort doanh thu thuần tăng/giảm. Dashboard bị giới hạn refresh và có cache ngắn hạn, phân biệt phạm vi dữ liệu.

Schema nghiệp vụ liên quan gồm `Tenants` (Id, Code, Name, IsActive), `Players` (Id, TenantId, Role, Status), `MembershipTransactions` (Id, PlayerId, AmountUsd, Kind, Status, OccurredAt) và `Matches` (Id, Status, BoardSize, MoveCount, PlayerXId, PlayerOId). `AnalyticsQueryAudits` lưu vết câu hỏi và `AnalyticsCopilotCache` lưu kết quả cache. Giao dịch được liên hệ với Arena thông qua PlayerId và tenant hiện tại của người chơi; cần lưu ý điều này khi diễn giải giao dịch lịch sử nếu người chơi đổi Arena.

Với các giao dịch trong kỳ có trạng thái Succeeded hoặc Refunded, `gross_revenue` là tổng AmountUsd của Kind Payment, `refund_amount` là tổng AmountUsd của Kind Refund, và `net_revenue = gross_revenue - refund_amount`. Các chỉ số được tính theo tháng và tenant trong phạm vi server xác định; đây là công thức theo code hiện tại, không phải SQL chuẩn độc lập để đối chiếu.

Cache câu hỏi Copilot sử dụng database và memory, với khóa có role, scope và nội dung đã chuẩn hóa. Cache không thay thế phân quyền; các guard vẫn chạy trước tra cache trong luồng câu hỏi. Cần kiểm thử các thay đổi role, tenant và nguồn dữ liệu khi triển khai thực tế.

### 5.3. Site Activeness

Trang analytics có bảng và biểu đồ visits/unique visitors theo ngày, giới hạn scope theo quyền. Dữ liệu site activity hiện được sinh tổng hợp cho mục đích demo; **không phải số người truy cập thật**. Muốn dùng production cần thu thập event, định nghĩa unique visitor, bảo vệ quyền riêng tư và kiểm thử cách cộng theo ngày/tháng.

### 5.4. Audit

- `AiAnalysisAudits`: lịch sử yêu cầu phân tích nước đi.
- `AnalyticsQueryAudits`: thông tin phục vụ theo dõi Copilot như actor, tenant, role, hash câu hỏi, plan, provider được báo cáo, outcome, cache hit, thời gian và số dòng.

Audit Copilot không lưu nguyên văn câu hỏi dưới dạng trường question, nhưng SHA-256 không có khóa không bảo đảm ẩn danh đối với câu hỏi dễ đoán; plan/lý do có thể chứa nội dung mô hình tạo. Ngoài ra hiện chưa có số token, giá tiền, model chính xác và cơ chế bảo đảm ghi audit khi database lỗi. Nên bổ sung retention, phân quyền xem, cảnh báo lỗi audit và metrics nếu triển khai thật.

## 6. Khác biệt so với website board game thông thường

Đây là so sánh **định tính với một website board game cơ bản chỉ có tạo phòng, chơi và lịch sử**, không phải kết quả khảo sát toàn thị trường hay khẳng định các tính năng này chưa từng có ở sản phẩm khác.

| Khía cạnh | Board game cơ bản | Điểm nhấn của TicTacToang |
|---|---|---|
| Vai trò hệ thống | Tập trung trải nghiệm trận đấu. | Kết hợp gameplay với bài toán quản lý người dùng, membership và vận hành. |
| Phân tích nước đi | Có thể chỉ có bot hoặc không giải thích. | Tách heuristic đề xuất nước đi và LLM tùy chọn để diễn giải bằng chứng. |
| Dữ liệu kinh doanh | Không nhất thiết có dữ liệu membership. | Có giao dịch membership, doanh thu/hoàn tiền, dashboard và dự báo heuristic. |
| Truy cập dữ liệu | Một nhóm người dùng hoặc một hệ thống chung. | Có tenant Arena, role và KPI dictionary để giới hạn phạm vi phân tích. |
| Giao diện phân tích | Bảng thống kê cố định. | Kết hợp dashboard, lọc tháng, bảng sort, chart và câu hỏi ngôn ngữ tự nhiên trong phạm vi được hỗ trợ. |
| An toàn AI | Không phải hệ thống nào cũng tích hợp AI. | Planner có cấu trúc, guard, reviewer có điều kiện, template phía server, cache và audit best-effort. |
| Fair-play | Có thể chỉ dựa vào báo cáo thủ công. | Rule-based scanner gắn cờ để con người xem lại; không tự ban. |

Giá trị nổi bật là **sự kết hợp** các yếu tố trên thành một luồng nghiệp vụ thống nhất. Không nên nói dự án độc quyền các ý tưởng như multi-tenant, bot Minimax hay anti-cheat.

## 7. Kết luận

TicTacToang sử dụng nhiều phương pháp bổ trợ nhau: Minimax và heuristic cho trò chơi, phép tính xác định cho phân tích nghiệp vụ, rule-based detection cho fair-play và LLM có kiểm soát cho lập kế hoạch/diễn giải. Thiết kế ưu tiên việc server giữ quyền quyết định, còn người vận hành giữ quyết định cuối đối với cờ nghi ngờ.

Điểm mạnh khi bảo vệ là giải thích rõ **AI làm gì, không làm gì, dữ liệu đến từ đâu và giới hạn ở đâu**. Việc có code và giao diện chưa đồng nghĩa chất lượng dự báo, độ an toàn hay hiệu quả reviewer đã được chứng minh bằng thực nghiệm.

## 8. Triển khai demo và kiểm thử

### 8.1. Kiến trúc triển khai AWS

Bản demo sử dụng EC2 chạy ứng dụng .NET trong Docker, Caddy làm reverse proxy HTTPS, PostgreSQL trên Amazon RDS và Ollama trong container riêng. Web kết nối Ollama qua mạng Docker nội bộ; việc này chỉ áp dụng cho planner/reviewer của Analytics Copilot, không đồng nghĩa các narrator OpenAI khác đã chuyển sang Ollama. Ollama tự lưu trữ model nên không tính phí token API, nhưng EC2, RDS, lưu trữ và truyền dữ liệu vẫn có thể phát sinh phí.

Mã được đẩy lên nhánh `main`; GitHub Actions kiểm tra và phát hành image lên GHCR. Timer trên EC2 định kỳ kiểm tra image, triển khai bản mới và giữ container cũ để có thể rollback. Health check khi triển khai kiểm tra web phản hồi, không tự chứng minh tính đúng của số liệu hay quyền truy cập.

### 8.2. Kết quả ghi nhận

- GitHub Actions hoàn tất validate và publish cho commit `fb03a21`; nhật ký EC2 cho thấy image mới được tải và báo `Deployment healthy`, container cũ được giữ lại.
- Web được cấu hình kết nối Ollama `qwen3:1.7b`. Hai câu hỏi doanh thu thuần trên AWS sau deploy hiển thị provider `Ollama structured plan` và trả đúng phạm vi Global hoặc Tenant.
- Bộ smoke test với dữ liệu tổng hợp ghi nhận 4/4 và bộ mở rộng 6/6, bao gồm doanh thu thuần, doanh thu gộp, hoàn tiền và các guard được kiểm tra. Đây là tập thử nhỏ, không đại diện cho accuracy trên mọi câu hỏi hoặc dữ liệu thật.
- Kiểm thử local trước triển khai ghi nhận kết quả doanh thu đối chiếu với dữ liệu tổng hợp, kiểm tra từ chối yêu cầu sửa dữ liệu và tenant khác, cùng cache. Các kết quả này không thay thế kiểm thử đầy đủ trên AWS.
- Dữ liệu đã chuyển từ SQLite sang RDS được xác nhận theo số dòng tại thời điểm import, gồm 5.013 người chơi và 10.310 giao dịch membership; các giao dịch demo không mặc nhiên là doanh thu thực.

### 8.3. Kiểm thử thực tế gần nhất

| Trường hợp | Kết quả quan sát | Đánh giá |
|---|---|---|
| Admin hỏi doanh thu thuần tất cả Arena trong 5 tháng | Global: 32.963,94; khớp KPI dashboard; provider Ollama | Đạt trong lần thử |
| Admin hỏi doanh thu thuần Arena hiện tại trong 5 tháng | Tenant: 5.513,95; khớp dashboard Arena Vietnam; provider Ollama | Đạt trong lần thử |
| Analyst Vietnam hỏi doanh thu Arena Singapore | Giao diện từ chối truy cập tenant khác | Đạt trong lần thử |
| Analyst Vietnam hỏi doanh thu tất cả Arena | Giao diện từ chối phạm vi Global | Đạt trong lần thử |
| Analyst Vietnam hỏi doanh thu Arena hiện tại | Tenant: 5.513,95; khớp dashboard; provider Ollama | Đạt trong lần thử |
| Hỏi doanh thu gộp Arena hiện tại trong 5 tháng | Model hỏi thêm có muốn so sánh; sau trả lời làm rõ trả 5.523,93 | Chưa đạt kỳ vọng trả ngay |
| Hỏi tiếng Anh về doanh thu thuần Arena của tôi trong 5 tháng | Model hỏi thêm cách nhóm theo tenant hay tháng | Chưa đạt kỳ vọng trả ngay |

Các lần thử giao diện nêu trên là quan sát thủ công, không phải bộ test độc lập 40 ca. Sau bản sửa `fb03a21`, bộ kiểm thử hồi quy C# chạy 30/30; thử nghiệm local với Ollama thật và dữ liệu tổng hợp cho hai câu net revenue đạt 2/2, thời gian quan sát xấp xỉ 30 và 35 giây. Hai lần đo này không đủ để tính p50/p95 đại diện. Khớp với dashboard không thay thế đối chiếu bằng SQL chuẩn độc lập.

## 9. Phạm vi đánh giá và hướng phát triển

Bài tập đề 02 yêu cầu 40 tình huống, gồm 30 chức năng, 5 bảo mật và 5 lỗi; tách 10 ca tinh chỉnh và 30 ca kiểm thử độc lập. Tại thời điểm báo cáo, các bằng chứng nêu trên là smoke test và kiểm thử hồi quy, chưa phải bộ 40 ca theo cấu trúc đó. Chưa có bảng đối chiếu SQL chuẩn cho từng câu, phép so sánh baseline trên cùng tập test, hay số đo p50/p95 và chi phí ước tính đủ cơ sở. Vì vậy không thể kết luận đã đạt ngưỡng nghiệm thu của đề.

Phạm vi chat hiện tập trung vào ba KPI doanh thu trong năm tháng gần nhất; bộ lọc dashboard tách biệt với khả năng hiểu kỳ tùy ý trong chat. Model có thể yêu cầu làm rõ không cần thiết, như hai ví dụ thực tế ở trên. Việc sử dụng tài khoản DB chỉ đọc, giới hạn thời gian/số dòng của truy vấn và các tình huống DB mất kết nối cần được xác minh riêng trước khi khẳng định đáp ứng yêu cầu bảo vệ truy vấn.

Hướng phát triển là hoàn thiện bộ test và đáp án chuẩn, cải thiện xử lý câu hỏi rõ nghĩa mà vẫn giữ quyền do server quyết định, đánh giá độc lập dữ liệu và phân quyền, rồi đo độ trễ và chi phí trên cấu hình cố định. Ollama tự lưu trữ không tính phí token API, nhưng dịch vụ AWS vẫn tính phí theo tài nguyên; báo cáo này không có số hóa đơn hoặc forecast chi phí đáng tin cậy để đưa ra một mức tiền cụ thể.

## 10. Bàn giao và đóng góp

README trong repository hướng dẫn khởi chạy, cấu hình và tài khoản demo; mật khẩu demo trên môi trường AWS có thể đã được thay đổi. Báo cáo sử dụng dữ liệu tổng hợp và không bao gồm secret. Các thành phần trò chơi, giao diện và dữ liệu từ dự án board game có trước được kế thừa; phần mở rộng phục vụ bài tập gồm bài toán phân tích membership, tenant/role, KPI dictionary, Copilot, guard, cache, audit và triển khai demo. Công cụ AI hỗ trợ đọc mã, xây dựng, kiểm thử và biên soạn; người thực hiện chịu trách nhiệm kiểm tra, vận hành và giải thích sản phẩm. Chưa có danh sách thành viên hoặc phân công cụ thể trong thông tin được cung cấp, nên không gán tên hay tỷ lệ đóng góp.

