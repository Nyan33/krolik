param([string]$ApiUrl, [string]$AssemblyPath, [string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase
[void][System.Reflection.Assembly]::LoadFrom($AssemblyPath)
$app = [krolik.App]::new()
$app.InitializeComponent()
$app.ShutdownMode = [System.Windows.ShutdownMode]::OnExplicitShutdown
[System.Threading.SynchronizationContext]::SetSynchronizationContext(
    [System.Windows.Threading.DispatcherSynchronizationContext]::new([System.Windows.Threading.Dispatcher]::CurrentDispatcher))
$flags = [System.Reflection.BindingFlags]'Instance,NonPublic'
$http = [krolik.ApiClient].GetField('client', $flags).GetValue([krolik.App]::Api)
$http.BaseAddress = [Uri]$ApiUrl

function Field($window, $name) { $window.GetType().GetField($name, $flags).GetValue($window) }
function Pump {
    $frame = [System.Windows.Threading.DispatcherFrame]::new()
    [void][System.Windows.Threading.Dispatcher]::CurrentDispatcher.BeginInvoke(
        [System.Windows.Threading.DispatcherPriority]::Background, [Action]{ $frame.Continue = $false })
    [System.Windows.Threading.Dispatcher]::PushFrame($frame)
    Start-Sleep -Milliseconds 5
}
function Await($task) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (-not $task.IsCompleted) {
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Desktop request timed out' }
        Pump
    }
    [void]$task.GetAwaiter().GetResult()
}
function Call($window, $method) { Await ($window.GetType().GetMethod($method, $flags).Invoke($window, @())) }
function Assert($condition, $message) { if (-not $condition) { throw $message } }
function Session($role) {
    $session = [krolik.UserSession]::new()
    $session.Login = 'desktop-check'; $session.Role = $role; $session.Token = 'test-token'
    if ($role -eq 'Client') { $session.ClientId = 7 }
    [krolik.App]::Api.Session = $session
}
function Render($window, $name, $width, $height) {
    $content = $window.Content
    $content.Background = $window.Background
    $content.Measure([System.Windows.Size]::new($width, $height))
    $content.Arrange([System.Windows.Rect]::new(0, 0, $width, $height))
    $content.UpdateLayout()
    if (-not $OutputDirectory) { return }
    [void][IO.Directory]::CreateDirectory($OutputDirectory)
    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($width, $height, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $background = [System.Windows.Media.DrawingVisual]::new()
    $drawing = $background.RenderOpen()
    $drawing.DrawRectangle($window.Background, $null, [System.Windows.Rect]::new(0,0,$width,$height))
    $drawing.Close()
    $bitmap.Render($background)
    $bitmap.Render($content)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [IO.File]::Create((Join-Path $OutputDirectory ($name + '.png')))
    try { $encoder.Save($stream) } finally { $stream.Dispose() }
}

foreach ($role in @('Admin','Operator','Client')) {
    Session $role
    $clientsWindow = [krolik.ClientsWindow]::new()
    Call $clientsWindow 'ReloadAsync'
    Assert ($clientsWindow.FindName('ClientsList').Items.Count -eq 1) ('Clients loading: ' + $role)
    $expectedTitle = if ($role -eq 'Client') { 'Мои данные' } else { 'Клиенты' }
    Assert ($clientsWindow.FindName('TitleText').Text -eq $expectedTitle) ('Starting screen: ' + $role)
    Assert ([krolik.ClientsWindow].GetMethod('Back_Click', $flags) -eq $null) 'Starting screen has an unnecessary Back action'
    $expectedSearchVisibility = if ($role -eq 'Client') { 'Collapsed' } else { 'Visible' }
    Assert ($clientsWindow.FindName('SearchPanel').Visibility -eq $expectedSearchVisibility) ('Client search permissions: ' + $role)
    Assert ($clientsWindow.FindName('AddButton').Visibility -eq $expectedSearchVisibility) ('Client add permissions: ' + $role)
    $expectedDeleteVisibility = if ($role -eq 'Admin') { 'Visible' } else { 'Collapsed' }
    Assert ($clientsWindow.FindName('DeleteButton').Visibility -eq $expectedDeleteVisibility) ('Client delete permissions: ' + $role)
    if ($role -ne 'Client') {
        $clientsWindow.FindName('SearchMode').SelectedIndex = 1
        while (Field $clientsWindow 'busy') { Pump }
        Assert ($clientsWindow.FindName('SearchLabel').Text -eq 'Точный номер договора') 'Contract search label is missing'
        Assert ($clientsWindow.FindName('SearchBox').MaxLength -eq 50) 'Contract number input length is incorrect'
        $clientsWindow.FindName('SearchBox').Text = 'QA-1'
        Call $clientsWindow 'ReloadAsync'
        Assert ($clientsWindow.FindName('ClientsList').Items.Count -eq 1) ('Contract owner search failed: ' + $role)
        if ($role -eq 'Admin') {
            $clientsWindow.FindName('ClientsList').SelectedIndex = 0
            Render $clientsWindow 'client-contract-search' 960 820
        }
        $clientsWindow.FindName('SearchBox').Text = 'QA'
        Call $clientsWindow 'ReloadAsync'
        Assert ($clientsWindow.FindName('ClientsList').Items.Count -eq 0) 'Contract search incorrectly accepted a partial number'
        Assert (-not $clientsWindow.FindName('ClientCardButton').IsEnabled) 'Empty search retained a selected client'
        Assert ($clientsWindow.FindName('StatusText').Text.Contains('полный номер')) 'Empty contract search gives no guidance'
        $reset = $clientsWindow.FindName('SearchPanel').Children[2].Children | Where-Object Content -eq 'Сбросить'
        $reset.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
        while (Field $clientsWindow 'busy') { Pump }
        Assert ($clientsWindow.FindName('SearchBox').Text -eq '' -and $clientsWindow.FindName('ClientsList').Items.Count -eq 1) 'Reset did not restore clients'
        $clientsWindow.FindName('SearchMode').SelectedIndex = 0
        while (Field $clientsWindow 'busy') { Pump }
        Assert ($clientsWindow.FindName('SearchBox').MaxLength -eq 150) 'Name search input length was not restored'
    }
    if ($role -eq 'Admin') {
        $clientsWindow.FindName('ClientsList').SelectedIndex = 0
        Render $clientsWindow 'clients' 960 760
    }
    $clientsWindow.Close()

    $window = [krolik.WorkspaceWindow]::new('contracts', $null, $null, $null, $null)
    Call $window 'LoadFilterChoices'
    Call $window 'Reload'
    $modules = Field $window 'modules'
    $list = Field $window 'list'
    Assert ((Field $window 'stateDate').Text.Contains([DateTime]::Today.Year.ToString())) ('Date must display its year: ' + (Field $window 'stateDate').Text)
    $expectedCount = if ($role -eq 'Admin') { 6 } elseif ($role -eq 'Operator') { 5 } else { 2 }
    Assert ($modules.Visibility -eq 'Visible' -and $modules.Items.Count -eq $expectedCount) ('Module permissions: ' + $role)
    Assert ($list.Items.Count -eq 1) ('Contract loading: ' + $role + ': ' + (Field $window 'status').Text)
    $actions = (Field $window 'actions').Children | Where-Object { $_ -is [System.Windows.Controls.Button] }
    $edit = $actions | Where-Object Content -eq 'Изменить'
    $delContract = $actions | Where-Object Content -eq 'Удалить'
    Assert (($role -eq 'Admin' -and $null -ne $delContract) -or ($role -ne 'Admin' -and $null -eq $delContract)) ('Contract delete button permissions: ' + $role)
    Assert (($role -eq 'Client' -and -not $edit) -or ($role -ne 'Client' -and $edit -and -not $edit.IsEnabled)) ('Read-only and selection permissions: ' + $role)
    $list.SelectedIndex = 0
    if ($role -ne 'Client') { Assert $edit.IsEnabled ('Selection did not enable editing: ' + $role) }
    (Field $window 'search').Text = 'QA-1'
    Call $window 'Reload'
    Assert ($list.SelectedItem.Data['ContractId'] -eq 11) ('Reload lost contract selection: ' + $role)
    Assert ((Field $window 'search').Text -eq 'QA-1') 'Reload lost the exact-number filter'
    (Field $window 'search').Clear()
    if ($role -eq 'Admin') {
        (Field $window 'agentFilter').SelectedIndex = 1
        (Field $window 'typeFilter').SelectedIndex = 1
        (Field $window 'stateFilter').SelectedIndex = 1
        Call $window 'Reload'
        Render $window 'contracts' 1000 850
        (Field $window 'stateFilter').SelectedIndex = 2
        Call $window 'Reload'
        Assert ($list.Items.Count -eq 0 -and -not $edit.IsEnabled) 'Empty filtered list retained a record or editing permission'
        (Field $window 'stateFilter').SelectedIndex = 1
        (Field $window 'search').Text = 'FAIL'
        Call $window 'Reload'
        Assert ($list.Items.Count -eq 0 -and (Field $window 'status').Text.Contains('Учебная ошибка соединения')) 'Failed request retained old records or hid the error'
        (Field $window 'search').Clear()
        Call $window 'Reload'
    }
    $modules.SelectedItem = 'Страховые случаи'
    while (Field $window 'busy') { Pump }
    Assert ((Field $window 'list').Items.Count -eq 2) ('Case loading: ' + $role)
    if ($role -eq 'Operator') {
        $caseDel = (Field $window 'actions').Children | Where-Object { $_ -is [System.Windows.Controls.Button] -and $_.Content -eq 'Удалить' }
        Assert ($null -ne $caseDel) 'Operator must have Delete button on cases'
        (Field $window 'list').SelectedIndex = 0
        Assert (-not $caseDel.IsEnabled) 'Operator must not delete paid insurance case'
        (Field $window 'list').SelectedIndex = 1
        Assert $caseDel.IsEnabled 'Operator must be able to delete unpaid insurance case'
    }
    (Field $window 'payoutFilter').SelectedIndex = 1
    Call $window 'Reload'
    Assert ((Field $window 'list').Items.Count -eq 1) ('Payout filter: ' + $role)
    if ($role -ne 'Client') {
        $modules.SelectedItem = 'Агенты'
        while (Field $window 'busy') { Pump }
        $agentActions = (Field $window 'actions').Children | Where-Object { $_ -is [System.Windows.Controls.Button] }
        $agentAdd = $agentActions | Where-Object Content -eq 'Добавить'
        if ($role -eq 'Admin') {
            Assert ($null -ne $agentAdd) 'Admin must be able to add agents'
        } else {
            Assert ($null -eq $agentAdd) 'Operator must not modify agents'
            Assert ((Field $window 'status').Text.Contains('(только просмотр)')) 'Operator agents view must indicate read-only'
        }
    }
    $modules.SelectedItem = 'Договоры'
    while (Field $window 'busy') { Pump }
    Assert ((Field $window 'list').Items.Count -eq 1) ('Return to contracts: ' + $role)
    $window.Close()

    $card = [krolik.ClientCardWindow]::new(7)
    Call $card 'Reload'
    Assert ((Field $card 'contracts').Items.Count -eq 1) ('Card contracts: ' + $role)
    Assert ((Field $card 'cases').Items.Count -eq 2) ('Card cases: ' + $role)
    Assert ((Field $card 'payouts').Items.Count -eq 1) ('Card payouts: ' + $role)
    Assert ((Field $card 'totals').Text.Contains('Выплат: 1')) ('Card totals: ' + $role)
    foreach ($empty in (Field $card 'emptyMessages').Values) { Assert ($empty.Visibility -eq 'Collapsed') ('False empty state: ' + $role) }
    $cardShotName = if ($role -eq 'Admin') { 'client-card' } else { $role + '-client-card' }
    Render $card $cardShotName 940 780
    $cardTabs = Field $card 'tabs'
    foreach ($cardWidth in @(760, 940)) {
        for ($tabIndex = 0; $tabIndex -lt $cardTabs.Items.Count; $tabIndex++) {
            $cardTabs.SelectedIndex = $tabIndex
            Render $card ('client-card-tab-' + $cardWidth + '-' + $tabIndex) $cardWidth 780
            foreach ($tab in $cardTabs.Items) {
                $clip = [System.Windows.Controls.Primitives.LayoutInformation]::GetLayoutClip($tab)
                Assert ($null -eq $clip -or ($clip.Bounds.Width -ge $tab.ActualWidth - 0.5 -and $clip.Bounds.Height -ge $tab.ActualHeight - 0.5)) ('Tab border is clipped: ' + $tab.Header + ' at width ' + $cardWidth)
            }
            Assert ($cardTabs.SelectedContent -eq $cardTabs.Items[$tabIndex].Content) ('Tab content did not switch: ' + $tabIndex)
        }
    }
    $card.Close()

    foreach ($resource in @('contracts','insurance-cases')) {
        $id = if ($resource -eq 'contracts') { 11 } else { 21 }
        $detailsWindow = [krolik.RecordDetailsWindow]::new($resource, $id)
        Call $detailsWindow 'Reload'
        Assert ($detailsWindow.Title.Contains('QA-1')) ('Details title lacks contract identity: ' + $role)
        $detailActions = (Field $detailsWindow 'actions').Children
        $detailEdit = $detailActions | Where-Object Content -eq 'Изменить'
        $detailDel = $detailActions | Where-Object Content -eq 'Удалить'
        Assert (($role -eq 'Client' -and -not $detailEdit) -or ($role -ne 'Client' -and $detailEdit)) ('Details editing permissions: ' + $role)
        Assert (($role -eq 'Admin' -and $null -ne $detailDel) -or ($role -ne 'Admin' -and $null -eq $detailDel)) ('Details delete permissions for contract/paid case: ' + $role)
        Assert (@((Field $detailsWindow 'values').Children | Where-Object { $_ -is [System.Windows.Controls.TextBox] }).Count -eq 0) 'Viewing a record must not expose editable inputs'
        if ($resource -eq 'contracts') {
            Assert (@((Field $detailsWindow 'values').Children | Where-Object Text -eq 'Дата заключения').Count -eq 1) 'Contract view omits signing date'
        }
        Render $detailsWindow ($role + '-' + $resource + '-details') 760 680
        $detailsWindow.Close()
    }
    Write-Output ($role + ': clients, module switching, filters, card, selection and permissions OK')
}
Session 'Client'
$rootCard = [krolik.ClientCardWindow]::new(7, $true)
Call $rootCard 'Reload'
Assert ($rootCard.Title -eq 'Страховая компания - Мои данные') 'Root client card title is incorrect'
Assert ($null -ne (Field $rootCard 'logoutButton')) 'Root client card must have a Logout button'
Assert ((Field $rootCard 'contracts').Items.Count -eq 1) 'Root client card did not load contracts'
$rootCard.Close()
Session 'Operator'
$unpaidDetails = [krolik.RecordDetailsWindow]::new('insurance-cases', 22)
Call $unpaidDetails 'Reload'
$unpaidDel = (Field $unpaidDetails 'actions').Children | Where-Object Content -eq 'Удалить'
Assert ($null -ne $unpaidDel) 'Operator must be able to delete unpaid case in details window'
$unpaidDetails.Close()
$userTask = [krolik.RecordEditor]::Create('users', $null, $null, $null)
Await $userTask
$userEditor = $userTask.Result
$userFields = Field $userEditor 'fields'
Assert (-not $userFields['ClientId'].IsEnabled) 'Staff account must not accept a client link'
$userFields['Role'].SelectedValue = 'Client'
Assert $userFields['ClientId'].IsEnabled 'Client role must allow selecting a profile'
$userFields['ClientId'].SelectedIndex = 1
Assert ($userFields['ClientId'].SelectedItem.Id -eq 7) 'Client profile choice is unavailable'
$userFields['Role'].SelectedValue = 'Admin'
Assert (-not $userFields['ClientId'].IsEnabled -and $userFields['ClientId'].SelectedItem.Id -eq 0) 'Switching to staff must clear the client link'
$userEditor.Close()
$loginWindow = [krolik.MainWindow]::new()
$loginWindow.FindName('LoginBox').Text = 'operator'
$loginWindow.FindName('PasswordBox').Password = 'preview-password'
Render $loginWindow 'login' 420 460
Assert ($loginWindow.FindName('LoginBox').Text -eq 'operator') 'Text input template lost its content'
Assert ($loginWindow.FindName('PasswordBox').Password -eq 'preview-password') 'Password input template lost its content'
$loginWindow.Close()
$editorWindow = [krolik.ClientEditorWindow]::new($null)
$editorWindow.FindName('SaveButton').RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
Assert ((Field $editorWindow 'feedback').ErrorCount -eq 7) 'Empty client form must identify every required field'
$editorWindow.FindName('LastNameBox').Text = 'Учебный'
Assert ((Field $editorWindow 'feedback').ErrorCount -eq 6) 'Correcting a field must clear its own error'
foreach ($formHeight in @(500,740)) {
    Render $editorWindow ('client-editor-errors-' + $formHeight) 480 $formHeight
    $saveButton = $editorWindow.FindName('SaveButton')
    $savePoint = $saveButton.TranslatePoint([System.Windows.Point]::new(0,0),$editorWindow.Content)
    Assert ($savePoint.Y -ge 0 -and $savePoint.Y + $saveButton.ActualHeight -le $editorWindow.Content.ActualHeight) 'Client save button is outside the visible form'
}
$editorWindow.Close()
$formatCheck = [krolik.ClientEditorWindow]::new($null)
$formatCheck.FindName('LastNameBox').Text = 'Иванов'
$formatCheck.FindName('FirstNameBox').Text = 'Иван'
$formatCheck.FindName('BirthDatePicker').SelectedDate = [DateTime]::new(1995, 5, 5)
$formatCheck.FindName('AddressBox').Text = 'г. Москва'
$formatCheck.FindName('PassportSeriesBox').Text = '12'
$formatCheck.FindName('PassportNumberBox').Text = 'abc'
$formatCheck.FindName('PhoneBox').Text = '123'
$formatCheck.FindName('SaveButton').RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
Assert ((Field $formatCheck 'feedback').ErrorCount -eq 3) 'Invalid passport series/number and phone must show 3 format errors'
$formatCheck.Close()
$noticeWindow = [krolik.NoticeWindow]::new($null, 'Удалить выбранную запись?', 'Удаление', $true)
Render $noticeWindow 'confirmation' 480 210
$noticeActions = $noticeWindow.Content.Children[$noticeWindow.Content.Children.Count - 1].Children
Assert ($noticeActions[0].IsCancel -and $noticeActions[0].IsDefault -and -not $noticeActions[1].IsDefault) 'Delete confirmation must default to Cancel'
$noticeWindow.Close()
$dateWindow = [krolik.WorkspaceWindow]::new('contracts', $null, $null, $null, $null)
$picker = Field $dateWindow 'stateDate'
[void]$picker.ApplyTemplate()
$datePopup = $picker.Template.FindName('PART_Popup', $picker)
Assert ($datePopup.Child -is [System.Windows.Controls.Calendar]) 'Date picker template disconnected its calendar'
$calendar = $datePopup.Child
$previousDate = [DateTime]::Today.AddDays(-1)
$calendar.SelectedDate = $previousDate
Assert ($picker.SelectedDate -eq $previousDate) 'Calendar selection no longer updates the date picker'
$calendarHost = [System.Windows.Window]::new()
$standaloneCalendar = [System.Windows.Controls.Calendar]::new()
$standaloneCalendar.SelectedDate = [DateTime]::Today
$calendarHost.Content = [System.Windows.Controls.StackPanel]::new()
$calendarHost.Content.Children.Add($standaloneCalendar) | Out-Null
Render $calendarHost 'calendar' 300 290
$calendarItem = $standaloneCalendar.Template.FindName('PART_CalendarItem', $standaloneCalendar)
$monthView = $calendarItem.Template.FindName('PART_MonthView', $calendarItem)
$dayHeaders = @($monthView.Children | Select-Object -First 7)
Assert (@($dayHeaders | Where-Object { $_ -is [System.Windows.Controls.TextBlock] -and -not [string]::IsNullOrWhiteSpace($_.Text) }).Count -eq 7) 'Calendar weekday captions are missing'
$nextMonth = $calendarItem.Template.FindName('PART_NextButton', $calendarItem)
$beforeMonth = $standaloneCalendar.DisplayDate
$nextMonth.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
Assert ($standaloneCalendar.DisplayDate.Month -eq $beforeMonth.AddMonths(1).Month) 'Calendar month navigation failed'
$calendarHeader = $calendarItem.Template.FindName('PART_HeaderButton', $calendarItem)
$calendarHeader.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
Assert ($standaloneCalendar.DisplayMode -eq 'Year') 'Calendar year navigation failed'
Render $calendarHost 'calendar-year' 300 290
$calendarHost.Close()
$dateWindow.Close()
$emptyCard = [krolik.ClientCardWindow]::new(8)
Call $emptyCard 'Reload'
foreach ($empty in (Field $emptyCard 'emptyMessages').Values) { Assert ($empty.Visibility -eq 'Visible') 'Empty card message missing' }
foreach ($open in (Field $emptyCard 'openButtons').Values) { Assert ($open.Visibility -eq 'Collapsed') 'Empty card contains a useless open action' }
$emptyCard.Close()
$focused = [krolik.WorkspaceWindow]::new('insurance-cases', 7, 11, 'Учебный клиент', 21)
Call $focused 'Reload'
Assert ((Field $focused 'modules').Visibility -eq 'Collapsed') 'Context selector should be hidden'
Assert ((Field $focused 'list').SelectedItem.Data['InsuranceCaseId'] -eq 21) 'Linked record not selected'
$focused.Close()

# Exercise the real Open click and modal view, using only the controlled HTTP server.
$navSource = [krolik.WorkspaceWindow]::new('contracts',$null,$null,$null,$null)
$navSource.WindowStartupLocation = 'Manual'; $navSource.Left = -20000; $navSource.Top = -20000; $navSource.ShowActivated = $false
$navSource.Show()
Call $navSource 'LoadFilterChoices'
while ((Field $navSource 'busy') -or -not (Field $navSource 'filters').IsEnabled) { Pump }
Call $navSource 'Reload'
(Field $navSource 'list').SelectedIndex = 0
$script:navFailure = $null
[void]$navSource.Dispatcher.BeginInvoke([System.Windows.Threading.DispatcherPriority]::ApplicationIdle,[Action]{
    $dialog = $null
    try {
        $dialog = @([System.Windows.Application]::Current.Windows | Where-Object { $_ -is [krolik.RecordDetailsWindow] -and $_.Owner -eq $navSource })[0]
        Assert ($null -ne $dialog) 'Open did not display a record card'
        Call $dialog 'Reload'
        while (Field $dialog 'busy') { Pump }
        Assert ($dialog.Resource -eq 'contracts' -and $dialog.RecordId -eq 11 -and $dialog.Title.Contains('QA-1')) 'Open displayed the wrong contract'
    } catch { $script:navFailure = $_.Exception.Message }
    finally { if ($dialog) { $dialog.Close() } }
})
$openRecord = (Field $navSource 'actions').Children | Where-Object Content -eq 'Открыть'
$openRecord.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
while (Field $navSource 'busy') { Pump }
Assert ($null -eq $script:navFailure) ('Record opening regression: ' + $script:navFailure)
Assert ((Field $navSource 'list').SelectedItem.Data['ContractId'] -eq 11) 'Returning from the record card lost the selected contract'
$navSource.Close()

$ancestor = [krolik.RecordDetailsWindow]::new('contracts',11)
$ancestor.WindowStartupLocation = 'Manual'; $ancestor.Left = -20000; $ancestor.Top = -20000; $ancestor.ShowActivated = $false
$ancestor.Show()
Call $ancestor 'Reload'
while (Field $ancestor 'busy') { Pump }
$related = [krolik.WorkspaceWindow]::new('insurance-cases',7,11,'Учебный клиент',$null,'QA-1')
$related.Owner = $ancestor
$related.WindowStartupLocation = 'Manual'; $related.Left = -20000; $related.Top = -20000; $related.ShowActivated = $false
$related.Show()
Call $related 'LoadFilterChoices'
while ((Field $related 'busy') -or -not (Field $related 'filters').IsEnabled) { Pump }
Call $related 'Reload'
(Field $related 'list').SelectedIndex = 0
$toContract = (Field $related 'actions').Children | Where-Object Content -eq 'К договору'
$toContract.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
Assert (-not $related.IsVisible -and $ancestor.IsVisible) 'To contract must return to the existing card'
Assert (@([System.Windows.Application]::Current.Windows | Where-Object { $_ -is [krolik.RecordDetailsWindow] -and $_.IsVisible -and $_.Resource -eq 'contracts' }).Count -eq 1) 'To contract created a duplicate card'
$ancestor.Close()

$cardAncestor = [krolik.ClientCardWindow]::new(7)
$cardAncestor.WindowStartupLocation = 'Manual'; $cardAncestor.Left = -20000; $cardAncestor.Top = -20000; $cardAncestor.ShowActivated = $false
$cardAncestor.Show()
Call $cardAncestor 'Reload'
while (Field $cardAncestor 'busy') { Pump }
$childWorkspace = [krolik.WorkspaceWindow]::new('contracts', $null, $null, $null, $null)
$childWorkspace.Owner = $cardAncestor
$childWorkspace.WindowStartupLocation = 'Manual'; $childWorkspace.Left = -20000; $childWorkspace.Top = -20000; $childWorkspace.ShowActivated = $false
$childWorkspace.Show()
Call $childWorkspace 'LoadFilterChoices'
while (Field $childWorkspace 'busy') { Pump }
Call $childWorkspace 'Reload'
(Field $childWorkspace 'list').SelectedIndex = 0
$toClientCard = (Field $childWorkspace 'actions').Children | Where-Object Content -eq 'Карточка клиента'
$toClientCard.RaiseEvent([System.Windows.RoutedEventArgs]::new([System.Windows.Controls.Button]::ClickEvent))
Assert (-not $childWorkspace.IsVisible -and $cardAncestor.IsVisible) 'OpenClientCard must return to existing ClientCardWindow'
Assert (@([System.Windows.Application]::Current.Windows | Where-Object { $_ -is [krolik.ClientCardWindow] -and $_.IsVisible }).Count -eq 1) 'OpenClientCard created a duplicate ClientCardWindow'
$cardAncestor.Close()

$formTask = [krolik.RecordEditor]::Create('contracts',$null,7,$null)
Await $formTask
$contractForm = $formTask.Result
Assert ($contractForm.Title -eq 'Страховая компания - Новый договор') 'Contract editor has an unexpected title'
$validate = $contractForm.GetType().GetMethod('ValidateInput',$flags)
Assert ($null -eq $validate.Invoke($contractForm,@())) 'Incomplete contract form passed validation'
Assert ((Field $contractForm 'feedback').ErrorCount -ge 3) 'Contract errors do not identify required fields'
$contractFields = Field $contractForm 'fields'
$contractFields['Number'].Text = 'VALID-TEST'
$contractFields['AgentId'].SelectedIndex = 0
$contractFields['InsuranceTypeId'].SelectedIndex = 0
$contractFields['CoverageAmount'].Text = '100000'
Assert ($null -ne $validate.Invoke($contractForm,@())) 'Complete contract form was incorrectly rejected'
$contractFields['CoverageAmount'].Text = '-10'
Assert ($null -eq $validate.Invoke($contractForm,@())) 'Negative coverage amount passed client validation'
Render $contractForm 'contract-editor-errors' 520 520
$footer = Field $contractForm 'footer'
$footerPoint = $footer.TranslatePoint([System.Windows.Point]::new(0,0),$contractForm.Content)
Assert ($footerPoint.Y + $footer.ActualHeight -le $contractForm.Content.ActualHeight) 'Record editor footer is outside the form'
$contractForm.Close()
$app.Shutdown()
Write-Output 'Contextual record selection OK'
