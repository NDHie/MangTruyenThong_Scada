UI DESIGN SYSTEM \- WINDOWS 11 FLUENT DESIGN (WPF .NET 8\)**

## **1\. Mục tiêu & Ngôn ngữ thiết kế**

Tài liệu này định nghĩa hệ thống quy chuẩn thị giác (Design Tokens), cấu trúc bố cục và quy tắc hiển thị thành phần giao diện cho ứng dụng desktop WPF (.NET 8.0) theo ngôn ngữ **Microsoft Fluent Design (Windows 11 Dark Mode)**.

* **Đặc trưng cốt lõi:** Phân tầng bề mặt bằng sắc độ tối (Surface Elevation), bo góc mềm mại, viền mảnh tương phản thấp, typography rõ ràng và biểu tượng vector nét mảnh đồng nhất.  
* **Thư viện nền tảng:**WPF-UI (Lepo.co, gói NuGet WPF-UI).

## **2\. Cấu hình khởi tạo bắt buộc (App.xaml & Window)**

### **2.1. Nạp tài nguyên toàn cục (App.xaml)**

Mọi dự án phải khai báo bộ từ điển giao diện tối của WPF-UI và file token tùy chỉnh tại App.xaml:

```xml
<Application x:Class="YourNamespace.App"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
    <Application.Resources>
        <ResourceDictionary>
            <ResourceDictionary.MergedDictionaries>
                <ui:ThemesDictionary Theme="Dark" />
                <ui:ControlsDictionary />
                <ResourceDictionary Source="pack://application:,,,/Resources/ThemeTokens.xaml"/>
            </ResourceDictionary.MergedDictionaries>
        </ResourceDictionary>
    </Application.Resources>
</Application>
```

### **2.2. Cửa sổ ứng dụng (FluentWindow)**

* Lớp cửa sổ chính kế thừa Wpf.Ui.Controls.FluentWindow thay cho System.Windows.Window.  
* Sử dụng \<ui:TitleBar /\> ở hàng đầu tiên (Grid.Row="0") để đồng bộ thanh tiêu đề với nền tối của ứng dụng, loại bỏ khung viền Win32 cổ điển.

## **3\. Design Tokens (Bảng màu & Kích thước chuẩn)**

### **3.1. Bảng màu bề mặt (Surface Hierarchy)**

Không sử dụng màu đen tuyệt đối (\#000000) hoặc trắng tuyệt đối (\#FFFFFF) cho diện tích lớn. Phân cấp không gian qua 4 tầng độ sáng:

* **Base / Workspace (\#181818):** Vùng làm việc chính, canvas đồ họa, nền danh sách dữ liệu lớn.  
* **Layer 1 / Chrome (\#202020):** Thanh tiêu đề cửa sổ (TitleBar), thanh điều hướng (Navigation), thanh trạng thái (Status Bar).  
* **Layer 2 / Panel (\#272727):** Các bảng điều khiển chức năng, thanh công cụ bên (Sidebar), nhóm chức năng (Group/Card).  
* **Layer 3 / Elevated & Hover (\#323232):** Nút bấm mặc định, ô nhập liệu, trạng thái di chuột (Hover) và menu nổi (Popup/ComboBox).

### **3.2. Viền & Phân cách (Borders & Dividers)**

* **Subtle Border (\#383838):** Độ dày 1px, dùng bao quanh Card, Panel và các control nhập liệu.  
* **Divider (\#2F2F2F):** Đường kẻ mảnh 1px phân tách các nhóm nội dung trong cùng một panel.

### **3.3. Màu nhấn & Trạng thái (Accent & Semantic Colors)**

Giữ 90% giao diện ở tông trung tính; chỉ dùng màu sắc có độ bão hòa cao cho điểm nhấn tương tác hoặc trạng thái hệ thống:

* **Primary Accent (\#4CC2FF / \#0078D4):** Hành động chính (Appearance="Primary"), tab đang chọn, thanh trượt (Slider), viền focus.  
* **Success / Active (\#2EA043):** Trạng thái sẵn sàng, hoạt động bình thường, xác nhận thực thi.  
* **Warning (\#D29922):** Trạng thái lưu ý, chờ xử lý, ngưỡng cảnh báo.  
* **Danger / Stop (\#DA3633):** Trạng thái lỗi, dừng khẩn cấp, hành động hủy/xóa.  
* **Text Hierarchy:**  
  * Văn bản chính: \#F3F3F3  
  * Văn bản phụ / Nhãn mô tả: \#A0A0A0  
  * Văn bản vô hiệu hóa (Disabled): \#606060

### **3.4. Hệ thống khoảng cách & Bo góc (Spacing & Corner Radius)**

Tuân thủ lưới không gian bội số của **4px**:

* **Khoảng cách tiêu chuẩn:** 4px (nội bộ icon-text), 8px (giữa các control liền kề), 12px (padding bên trong Card/Panel), 16px (khoảng cách giữa các khu vực chức năng).  
* **Bo góc (CornerRadius):**  
  * 4px: CheckBox, Badge, Thanh cuộn (ScrollBar), Tooltip.  
  * 6px: Button, TextBox, ComboBox, ToggleSwitch.  
  * 8px: Card, Panel chứa nhóm chức năng, Menu thả xuống.

## **4\. Typography & Biểu tượng (Iconography)**

* **Font chính:** Segoe UI Variable (fallback: Segoe UI), kích thước tiêu chuẩn 13px (Normal) cho nội dung, 14px (SemiBold) cho tiêu đề nhóm, 18px (SemiBold) cho tiêu đề phân khu.  
* **Font dữ liệu số & kỹ thuật:** Cascadia Mono hoặc Consolas (bắt buộc cho các bộ đếm, tọa độ, thông số đo lường biến thiên liên tục để cố định độ rộng ký tự, triệt tiêu hiện tượng rung lắc chiều ngang).  
* **Hệ thống Icon:** Sử dụng \<ui:SymbolIcon Symbol="..." /\> của WPF-UI (nét mảnh, kích thước chuẩn 16px trong nút bấm và 20px–24px trên thanh công cụ lớn). Tuyệt đối không dùng ảnh bitmap/PNG cho biểu tượng giao diện.

## **5\. Quy chuẩn từng nhóm Control & Kiến trúc UI**

* **Nút bấm (ui:Button):** Chiều cao tối thiểu 32px, padding ngang 12px, bo góc 6px. Dùng thuộc tính Appearance="Primary", Secondary hoặc Transparent theo cấp độ ưu tiên.  
* **Thẻ chứa nhóm chức năng (ui:Card hoặc Border):** Thay thế hoàn toàn GroupBox mặc định bằng Border nền \#272727, viền 1px \#383838, bo góc 8px, padding 12px, tiêu đề đặt ở góc trên bên trái.  
* **Bảng dữ liệu (ui:DataGrid):** Loại bỏ đường kẻ lưới dọc; chỉ giữ đường phân cách ngang mảnh \#2F2F2F. Header nền \#252526, chữ \#A0A0A0, chiều cao hàng 32px–36px.  
* **Quy tắc quản lý Style:** Toàn bộ màu sắc, kích thước và style tùy biến phải định nghĩa tập trung trong Resources/ThemeTokens.xaml dưới dạng StaticResource/DynamicResource; không hardcode mã màu trực tiếp trên từng file XAML.  
* **Bố cục:** Ưu tiên Grid (sử dụng đơn vị \* và Auto) kết hợp DockPanel để đảm bảo khả năng co giãn linh hoạt theo kích thước cửa sổ.

\---