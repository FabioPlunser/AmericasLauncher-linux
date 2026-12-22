#!/usr/bin/env python3
"""Turns one of the Windows launcher's WPF .xaml files into Avalonia .axaml: stdin to stdout.

It only makes the mechanical changes. tools/sync-from-windows.py runs it over the old and the new Windows file and
merges the difference into the Linux page, so what was changed there by hand stays.
"""
import re
import sys

s=sys.stdin.buffer.read().decode('utf-8-sig').replace('\r\n','\n')
s=re.sub(r'(<\w[\w:.]*[^<>]*?\s)Style="\{(Static|Dynamic)Resource',lambda m:m.group(1)+'Theme="{'+m.group(2)+'Resource',s)
s=re.sub(r'\bVisibility="Collapsed"','IsVisible="False"',s)
s=re.sub(r'\bVisibility="Visible"','IsVisible="True"',s)
s=re.sub(r'\bVisibility="\{Binding Visibility,','IsVisible="{Binding IsVisible,',s)
s=re.sub(r'(?<![\w.])ToolTip="','ToolTip.Tip="',s)
s=re.sub(r' TextOptions\.TextFormattingMode="Display"','',s)
s=re.sub(r'TextOptions\.TextFormattingMode="Display" ','',s)
s=s.replace('BitmapScalingMode','BitmapInterpolationMode')
s=s.replace('StaysOpen="False" AllowsTransparency="True"','IsLightDismissEnabled="True"')
s=s.replace('ItemContainerStyle=','ItemContainerTheme=')
s=s.replace('StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round"','')
s=s.replace('{x:Static local:CoverPortraits','{x:Static app:CoverPortraits').replace('CoverPortraits.PlainVisibility','CoverPortraits.Plain').replace('CoverPortraits.ArtVisibility','CoverPortraits.HasArt')
def chk(m):
    t=m.group(0)
    c=re.search(r'(?<![\w.])Checked="(\w+)"',t) or re.search(r'(?<![\w.])Unchecked="(\w+)"',t)
    if not c: return t
    n=c.group(1)
    end='/>' if t.endswith('/>') else '>'
    b=t[:-len(end)]
    b=re.sub(r'\s*(?<![\w.])(Unc|C)hecked="\w+"','',b)
    return b.rstrip()+f' IsCheckedChanged="{n}_CheckedChanged"'+end
s=re.sub(r'<(CheckBox|RadioButton|ToggleButton)\b(?:[^<>"]|"[^"]*")*>',chk,s)
s=re.sub(r'<ImageBrush x:Name="\w+"','<ImageBrush',s)
s=s.replace('Panel.ZIndex=','ZIndex=').replace('Text.TextDecorations','TextDecorations')
s=re.sub(r'DisplayMemberPath="(\w+)"',r'DisplayMemberBinding="{Binding \1}"',s)
s=re.sub(r'SelectedValuePath="(\w+)"',r'SelectedValueBinding="{Binding \1}"',s)
s=s.replace(' Typography.NumeralAlignment="Tabular"','')
s=re.sub(r'\s*IsVisibleChanged="\w+"','',s)
s=re.sub(r'\n[ ]*VirtualizingPanel.IsVirtualizing="False"','',s)
s=re.sub(r'<TextBlock\.Effect>.*?</TextBlock\.Effect>','',s)
def btn(m):
    return m.group(1)+'<Button Theme="{StaticResource '+m.group(4)+'}" '+m.group(2)+'>\n'+m.group(3)+'<Button.Styles>\n'+m.group(3)+'    <Style Selector="Button"/>\n'+m.group(3)+'    <Style Selector="Button:disabled"><Setter Property="IsVisible" Value="False"/></Style>\n'+m.group(3)+'</Button.Styles>'
s=re.sub(r'([ ]*)<Button ([^<>]*)>\n([ ]*)<Button\.Style>\s*<Style TargetType="Button" BasedOn="\{StaticResource (\w+)\}">\s*<Style\.Triggers>\s*<Trigger Property="IsEnabled" Value="False">\s*<Setter Property="Visibility" Value="Collapsed"/>\s*</Trigger>\s*</Style\.Triggers>\s*</Style>\s*</Button\.Style>',btn,s)
sys.stdout.buffer.write(s.encode())
